// <copyright file="NativeHudLayoutTests.GuildLeve.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Collections.Concurrent;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

using Dalamud.Game;

using Echoglossian.Mock.Hosting;

using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.AddonHandlers.Quest;
using Echoglossian.NativeUI.Helpers;

using FFXIVClientStructs.FFXIV.Component.GUI;

using Xunit;

namespace Echoglossian.Mock.Tests;

public sealed partial class NativeHudLayoutTests
{
    /// <summary>Resolves a real leve against the installed client data without a running game.</summary>
    [Fact]
    public async Task GuildLeveReadsClientSheet()
    {
        using var fixture = PreviewOwnedHostedSessionFixture.Create();
        await using var session = await HostedPreviewPluginSessionFactory.StartAsync(fixture.Options);
        var manager = Echoglossian.DManager;
        var row = manager.GetExcelSheet<Lumina.Excel.Sheets.Leve>(ClientLanguage.English)
            .Where(item => item.RowId != 0 && item.ClassJobLevel > 0)
            .GroupBy(item => (Name: item.Name.ExtractText().Trim(), item.ClassJobLevel))
            .First(group => group.Key.Name.Length > 0 && group.Count() == 1).Single();
        var sheet = LeveLuminaResolver.Load(manager, ClientLanguage.English, CancellationToken.None);
        Assert.True(sheet.TryResolve(row.Name.ExtractText(), $"Lv. {row.ClassJobLevel}", out var id));
        Assert.Equal(row.RowId, id);
    }

    /// <summary>Never borrows an ID from another level, a duplicate row or a truncated name.</summary>
    [Fact]
    public void GuildLeveRejectsAmbiguousSheetRows()
    {
        var sheet = new LeveLuminaResolver();
        sheet.Add(12, "A Delivery", 10);
        sheet.Add(13, "A Delivery", 15);
        sheet.Add(14, "A Delivery", 15);
        Assert.True(sheet.TryResolve("A Delivery", "Lv. 10", out var id));
        Assert.Equal(12u, id);
        Assert.False(sheet.TryResolve("A Delivery", "Lv. 15", out _));
        Assert.False(sheet.TryResolve("A Delivery", "Lv. 10-15", out _));
        Assert.False(sheet.TryResolve("A Del...", "Lv. 10", out _));
        Assert.False(sheet.TryResolve("A Delivery", "Lv. 20", out _));
    }

    /// <summary>Checks the draw budget independently of the host frame rate.</summary>
    [Fact]
    public void GuildLeveBoundsRepeatedDraws()
    {
        var handler = new GuildLeveHandler(new Config(), null!, null!);
        var reads = 0;
        for (var tick = 0; tick < 600; tick++)
        {
            if (handler.ShouldRead(tick))
            {
                reads++;
            }
        }

        Assert.Equal(4, reads);
        Assert.True(handler.ShouldRead(600));
    }

    /// <summary>Checks the filter, selector, sheet label and empty message without capturing unrelated labels.</summary>
    [Fact]
    public unsafe void GuildLeveBrowserLabels()
    {
        this.WithJournalStubs(() =>
        {
            var handler = new GuildLeveHandler(new Config(), null!, null!);
            var addon = new AtkUnitBase();
            var tree = new AtkComponentNode { Type = (NodeType)1001, NodeFlags = NodeFlags.Visible };
            var filter = new AtkComponentNode { Type = (NodeType)1001, NodeFlags = NodeFlags.Visible };
            var category = new AtkComponentNode { Type = (NodeType)1001, NodeFlags = NodeFlags.Visible };
            byte* buffers = stackalloc byte[4096 * 5];
            var empty = JournalText(24, null, buffers, "No guildleves available.");
            var group = JournalText(3, (AtkResNode*)&filter, buffers + 4096, "All levels");
            var craft = JournalText(2, (AtkResNode*)&category, buffers + 8192, "Fieldcraft");
            var allowances = JournalText(9, null, buffers + 12288, "Allowances");
            allowances.TextId = 599;
            var unrelated = JournalText(3, null, buffers + 16384, "Unrelated");
            AtkResNode** filterNodes = stackalloc AtkResNode*[3] { null, null, (AtkResNode*)&group };
            AtkResNode** categoryNodes = stackalloc AtkResNode*[4] { null, null, null, (AtkResNode*)&craft };
            AtkResNode** rows = stackalloc AtkResNode*[2] { null, (AtkResNode*)&filter };
            var filterComponent = JournalComponent(&filter, filterNodes, 3);
            var categoryComponent = JournalComponent(&category, categoryNodes, 4);
            var treeComponent = JournalComponent(&tree, rows, 2);
            filter.Component = &filterComponent;
            category.Component = &categoryComponent;
            tree.Component = &treeComponent;
            AtkResNode** roots = stackalloc AtkResNode*[22];
            for (var i = 0; i < 22; i++)
            {
                roots[i] = null;
            }

            roots[4] = (AtkResNode*)&allowances;
            roots[5] = (AtkResNode*)&unrelated;
            roots[10] = (AtkResNode*)&empty;
            roots[11] = (AtkResNode*)&tree;
            roots[21] = (AtkResNode*)&category;
            addon.UldManager.NodeList = roots;
            addon.UldManager.NodeListCount = 22;
            var labels = handler.CaptureLivePayload(&addon).TextNodes;
            Assert.Equal(4, labels.Count);
            Assert.Equal("All levels", labels["3:0"]);
            Assert.Equal("Fieldcraft", labels["2:0"]);
            Assert.Equal("Allowances", labels["9:0"]);
            Assert.Equal("No guildleves available.", labels["24:0"]);
            Assert.Equal(0, titleWrites);
        });
    }

    /// <summary>Replays the title/level pair, a repaint and a new selection at the same address.</summary>
    [Theory]
    [InlineData(JournalTranslationDisplayMode.NativeUiTranslation, 1, null)]
    [InlineData(JournalTranslationDisplayMode.TooltipTranslation, 0, "Uma entrega")]
    [InlineData(JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips, 1, "A Delivery")]
    public void GuildLeveRecycledRow(JournalTranslationDisplayMode mode, int writes, string? tooltip)
    {
        this.WithJournalStubs(() => ReplayGuildLeve(mode, writes, tooltip));
    }

    /// <summary>Uses the same ULD shape as the browser probe with a pre-resolved translation.</summary>
    private static unsafe void ReplayGuildLeve(JournalTranslationDisplayMode mode, int writes, string? tooltip)
    {
        var config = new Config { TranslateJournal = true, JournalTranslationDisplayMode = mode };
        var hover = new HoverTooltipManager(config, null!, null!, _ => null);
        var sheet = new LeveLuminaResolver();
        sheet.Add(42, "A Delivery", 10);
        sheet.Add(87, "New Order", 10);
        var handler = new GuildLeveHandler(config, hover, null!, sheet);
        var addon = new AtkUnitBase();
        var tree = new AtkComponentNode { Type = (NodeType)1001, NodeFlags = NodeFlags.Visible };
        var row = new AtkComponentNode { Type = (NodeType)1001, NodeFlags = NodeFlags.Visible };
        byte* titleBuffer = stackalloc byte[4096];
        byte* levelBuffer = stackalloc byte[4096];
        var title = JournalText(3, (AtkResNode*)&row, titleBuffer, "A Delivery");
        var level = JournalText(4, (AtkResNode*)&row, levelBuffer, "Lv. 10");
        AtkResNode** cells = stackalloc AtkResNode*[5] { null, null, null, (AtkResNode*)&level, (AtkResNode*)&title };
        var rowComponent = JournalComponent(&row, cells, 5);
        row.Component = &rowComponent;
        AtkResNode** rows = stackalloc AtkResNode*[41];
        AtkResNode** roots = stackalloc AtkResNode*[12];
        for (var i = 0; i < 41; i++)
        {
            rows[i] = null;
        }

        for (var i = 0; i < 12; i++)
        {
            roots[i] = null;
        }

        rows[40] = (AtkResNode*)&row;
        var treeComponent = JournalComponent(&tree, rows, 41);
        tree.Component = &treeComponent;
        roots[11] = (AtkResNode*)&tree;
        addon.UldManager.NodeList = roots;
        addon.UldManager.NodeListCount = 12;
        var original = handler.CaptureLivePayload(&addon);
        Assert.Equal("A Delivery", Assert.Single(original.TextNodes).Value);
        var translated = new DbFirstGameWindowPayload([], [], new() { ["Leve:42"] = "Uma entrega" });
        var source = new SourceClientLanguage("en", "en");
        for (var i = 0; i < 3; i++)
        {
            handler.ApplyPayload(&addon, source, original, translated, "leve", mode);
        }

        Assert.Equal("Leve:42", Assert.Single(handler.CaptureLivePayload(&addon).TextNodes).Key);
        Assert.Equal(writes, titleWrites);
        Assert.Equal(writes == 0 ? "A Delivery" : "Uma entrega", title.NodeText.ToString());
        Assert.Equal("Lv. 10", level.NodeText.ToString());
        if (tooltip == null)
        {
            Assert.Empty(GuildLeveEntries(hover));
        }
        else
        {
            Assert.Equal(tooltip, Assert.Single(GuildLeveEntries(hover)).Value.Body);
        }

        SetVisibleTitle(&title, "A Delivery");
        handler.ApplyPayload(&addon, source, original, translated, "leve", mode);
        Assert.Equal(writes * 2, titleWrites);
        SetVisibleTitle(&title, "New Order");
        var changed = handler.CaptureLivePayload(&addon);
        Assert.False(handler.TryCleanupStaleTextNodePayload(&addon, changed));
        Assert.Equal("Leve:87", Assert.Single(changed.TextNodes).Key);
        Assert.Equal("New Order", Assert.Single(changed.TextNodes).Value);
        Assert.Equal("New Order", title.NodeText.ToString());
        level.NodeId = 7;
        Assert.True(handler.CaptureLivePayload(&addon).IsEmpty);
        level.NodeId = 4;
        row.NodeFlags = 0;
        Assert.True(handler.CaptureLivePayload(&addon).IsEmpty);
    }

    /// <summary>Inspects registered text without invoking the ImGui renderer.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "entries")]
    private static extern ref ConcurrentDictionary<string, HoverTooltipEntry> GuildLeveEntries(HoverTooltipManager manager);
}

// <copyright file="NativeHudLayoutTests.UnendingCodex.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Collections.Generic;
using System.Threading.Tasks;
using Dalamud.Game;
using Echoglossian.Cache;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.Helpers;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Xunit;
using Entry = Echoglossian.NativeUI.AddonHandlers.Common.UnendingCodexHandler.Entry;
using Selection = Echoglossian.NativeUI.AddonHandlers.Common.UnendingCodexHandler.Selection;

namespace Echoglossian.Mock.Tests;

/// <summary>Checks Codex presentation with simulated native text nodes.</summary>
public sealed partial class NativeHudLayoutTests
{
    /// <summary>Verifies the actual English sheet, including shared unlocks and repeated subrows.</summary>
    [Fact]
    public async Task Codex_UnlockQuestDoesNotIdentifyTheEntry()
    {
        using var session = await new TestBoot().StartPluginAsync();
        var data = global::Echoglossian.Echoglossian.DManager;
        var entries = UnendingCodexHandler.ReadCatalog(data, ClientLanguage.English);
        var sheet = data.GetSubrowExcelSheet<AkatsukiNote>(ClientLanguage.English);
        var first = sheet.GetSubrow(1, 0);
        var second = sheet.GetSubrow(2, 0);
        Assert.Equal(first.UnlockOnQuest.RowId, second.UnlockOnQuest.RowId);
        Assert.Equal(new Entry(2, 4, "Tataru Taru"), entries[first.Text.Value.Text.ExtractText().ReplaceLineEndings("\n")]);
        Assert.Equal(new Entry(6, 7, "The Scions of the Seventh Dawn"), entries[second.Text.Value.Text.ExtractText().ReplaceLineEndings("\n")]);
        var earlier = sheet.GetSubrow(6, 0);
        var later = sheet.GetSubrow(6, 1);
        Assert.NotEqual(earlier.UnlockOnQuest.RowId, later.UnlockOnQuest.RowId);
        Assert.Equal(earlier.Text.RowId, later.Text.RowId);
        Assert.NotEqual(earlier.Subtitle.RowId, later.Subtitle.RowId);
        Assert.Equal(new Entry(20, 22, "Krile Baldesion"), entries[later.Text.Value.Text.ExtractText().ReplaceLineEndings("\n")]);
    }

    /// <summary>Checks the four localized catalogs against the referenced text rows and the shared batch size.</summary>
    [Fact]
    public async Task Codex_LocalizedParagraphsFitTheSharedTranslationBatches()
    {
        using var session = await new TestBoot().StartPluginAsync();
        var data = global::Echoglossian.Echoglossian.DManager;
        var sawLongBody = false;
        foreach (var language in new[] { ClientLanguage.English, ClientLanguage.Japanese, ClientLanguage.German, ClientLanguage.French })
        {
            var entries = UnendingCodexHandler.ReadCatalog(data, language);
            var strings = data.GetExcelSheet<AkatsukiNoteString>(language);
            Assert.NotEmpty(entries);
            foreach (var (body, entry) in entries)
            {
                Assert.Equal(strings.GetRow(entry.TitleId).Text.ExtractText(), entry.Title);
                var row = strings.GetRow(entry.BodyId).Text;
                Assert.Equal(row.ExtractText().ReplaceLineEndings("\n"), body);
                Assert.Equal(body, UnendingCodexHandler.ReadSource(row.Data.Span, row.ToString()).ReplaceLineEndings("\n"));
                sawLongBody |= body.Length > 4000;
                var selected = new Selection(entry, "1:0", "2:0", body);
                var source = selected.BuildSource();
                foreach (var (key, text) in source.TextNodes)
                {
                    Assert.InRange($"t{key}|{text}".Length, 1, 4000);
                    Assert.False(string.IsNullOrWhiteSpace(text));
                }

                Assert.Equal(body, selected.Project(source).TextNodes["2:0"]);
            }
        }

        Assert.True(sawLongBody);
    }

    /// <summary>A late result for another entry cannot replace the current payload on the same nodes.</summary>
    [Fact]
    public async Task Codex_LateCommitKeepsBothPagesAvailableByExactSource()
    {
        using var session = await new TestBoot().StartPluginAsync();
        var scope = new TranslationReuseScope("en", "pt", 0, false);
        var page = new Selection(new(2, 4, "Title"), "1:0", "2:0", "First");
        var first = page.BuildSource();
        var second = new Selection(new(6, 7, "Title"), "1:0", "2:0", "Second").BuildSource();
        var early = new DbFirstGameWindowPayload(new(), new(), new() { ["s6"] = "Título", ["s7:000"] = "Segundo" });
        var late = new DbFirstGameWindowPayload(new(), new(), new() { ["s2"] = "Título", ["s4:000"] = "Primeiro" });
        const string name = UnendingCodexHandler.Name;
        const string version = "7.3";
        foreach (var (source, target) in new[] { (second, early), (first, late) })
        {
            var row = new GameWindow(name, source.Serialize(), "en", target.Serialize(), "pt", 0, version, null, null);
            Assert.True(await global::Echoglossian.Echoglossian.PersistGameWindowAsync(row));
        }

        Assert.Equal(early.Serialize(), GameWindowCacheManager.TryFindMatch(name, scope, version, second.Serialize())?.TranslatedWindowStrings);
        Assert.Equal(late.Serialize(), GameWindowCacheManager.TryFindMatch(name, scope, version, first.Serialize())?.TranslatedWindowStrings);
        var reopened = page with { TitleKey = "5:0", BodyKey = "9:1" };
        var handler = new UnendingCodexHandler(new Config(), null!, null!);
        var json = reopened.BuildSource().Serialize();
        Assert.Equal(late.Serialize(), handler.FindCachedGameWindow(scope, "7.4", json, null)?.TranslatedWindowStrings);
        var changed = page with { Body = "Updated" };
        Assert.Null(handler.FindCachedGameWindow(scope, "7.4", changed.BuildSource().Serialize(), null));
        Assert.Null(handler.FindCachedGameWindow(new TranslationReuseScope("en", "es", 0, false), "7.4", json, null));
        Assert.Null(handler.FindCachedGameWindow(new TranslationReuseScope("en", "pt", 1, true), "7.4", json, null));
    }

    /// <summary>Replays duplicate IDs, a width boundary and an unchanged second draw.</summary>
    [Theory]
    [InlineData(JournalTranslationDisplayMode.TooltipTranslation, 100, 0, "Texto")]
    [InlineData(JournalTranslationDisplayMode.NativeUiTranslation, 100, 2, null)]
    [InlineData(JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips, 100, 2, "Body")]
    [InlineData(JournalTranslationDisplayMode.NativeUiTranslation, 99, 0, "Texto")]
    [InlineData(JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips, 99, 0, "Texto")]
    [InlineData(JournalTranslationDisplayMode.NativeUiTranslation, 100, 0, "Texto", true)]
    public unsafe void Codex_ModeProtectsListAndFallsBackOnOverflow(
        JournalTranslationDisplayMode mode, int width, int expectedWrites, string? reader, bool encoded = false)
    {
        var setter = AtkTextNode.Addresses.SetText.Value;
        try
        {
            AtkResNode.Addresses.IsVisible.Value = (nint)(delegate* unmanaged<AtkResNode*, byte>)&ReadVisible;
            AtkTextNode.Addresses.SetText.Value = (nint)(delegate* unmanaged<AtkTextNode*, byte*, void>)&WriteTitle;
            titleWrites = 0;
            measuredWidth = 100;
            var config = new Config();
            var handler = new UnendingCodexHandler(config, new HoverTooltipManager(config, null!, null!, null!), null!);
            var list = new AtkTextNode { NodeId = 3, Type = NodeType.Text, NodeFlags = NodeFlags.Visible };
            var title = new AtkTextNode { NodeId = 3, Type = NodeType.Text, NodeFlags = NodeFlags.Visible, Width = 100, Height = 20 };
            var body = new AtkTextNode { NodeId = 4, Type = NodeType.Text, NodeFlags = NodeFlags.Visible, Width = (ushort)width, Height = 20 };
            byte* buffer = stackalloc byte[768];
            list.NodeText.StringPtr = buffer;
            title.NodeText.StringPtr = buffer + 256;
            body.NodeText.StringPtr = buffer + 512;
            title.NodeText.BufSize = body.NodeText.BufSize = list.NodeText.BufSize = 256;
            SetVisibleTitle(&list, "List");
            SetVisibleTitle(&title, "Title");
            var raw = encoded ? "First\u0002\u0010\u0001\u0003Second" : "Body";
            SetVisibleTitle(&body, raw);
            var source = UnendingCodexHandler.ReadSource(body.NodeText.AsSpan(), body.NodeText.ToString());
            Assert.Equal(encoded ? "First\nSecond" : "Body", source.ReplaceLineEndings("\n"));
            var nodes = stackalloc AtkResNode*[] { (AtkResNode*)&list, (AtkResNode*)&title, (AtkResNode*)&body };
            var addon = new AtkUnitBase();
            addon.UldManager.NodeList = nodes;
            addon.UldManager.NodeListCount = 3;
            var entries = new Dictionary<string, Entry> { [source.ReplaceLineEndings("\n")] = new(2, 4, "Title") };
            var translated = new DbFirstGameWindowPayload(new(), new(), new() { ["3:1"] = "Título", ["4:0"] = "Texto" });
            for (var draw = 0; draw < 2; draw++)
            {
                var selected = handler.SelectVisiblePair(entries, handler.CaptureVisibleTextNodes(&addon));
                Assert.Equal(2, selected.Count);
                Assert.Equal("Title", selected["3:1"]);
                Assert.Equal(source, selected["4:0"]);
                var original = new DbFirstGameWindowPayload(new(), new(), selected);
                handler.ApplyPayload(&addon, new SourceClientLanguage("en", "en"), original, translated, "page", mode);
            }

            Assert.Equal(expectedWrites, titleWrites);
            Assert.Equal("List", list.NodeText.ToString());
            Assert.Equal(expectedWrites == 0 ? "Title" : "Título", title.NodeText.ToString());
            Assert.Equal(expectedWrites == 0 ? raw : "Texto", body.NodeText.ToString());
            Assert.Equal(reader, handler.ReaderBody);
            Assert.Equal(mode == JournalTranslationDisplayMode.TooltipTranslation ? 0 : encoded ? 1 : 2, measurements);
        }
        finally
        {
            AtkTextNode.Addresses.SetText.Value = setter;
        }
    }
}

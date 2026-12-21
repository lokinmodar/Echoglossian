// <copyright file="NativeHudLayoutTests.ScenarioTree.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Dalamud.Game;
using Dalamud.Game.Addon.Lifecycle;

using Echoglossian.Mock.Hosting;
using Echoglossian.Mock.Scenarios;
using Echoglossian.NativeUI.AddonHandlers.Quest;
using Echoglossian.NativeUI.Helpers;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

using Xunit;

using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Mock.Tests;

/// <summary>Exercises the main scenario HUD against the same quest sheet and cache key as ToDoList.</summary>
public sealed partial class NativeHudLayoutTests
{
    private const string Title = "A Past, Not Yet Come to Pass";
    private const string Translation = "Um passado que ainda não se concretizou.";
    private const string ClippedTitle = "Um passado que ainda não se concretiz...";
    private static int titleWrites;
    private static int sequenceReads;
    private int reads;
    private int requests;
    private int hoverCalls;

    /// <summary>Exercises one scenario while all native buffers are still on the stack.</summary>
    private unsafe delegate void ScenarioTreeCheck(
        ScenarioTreeHandler handler,
        Config config,
        AtkUnitBase* addon,
        AgentScenarioTree.AgentScenarioTreeData* agent,
        AtkTextNode* title,
        AtkComponentBase* button);

    /// <summary>Checks a label the game shrank inside an otherwise full-sized button.</summary>
    [Fact]
    public unsafe void ScenarioTree_FitsNarrowLabelWithoutExpandingItsBackground()
    {
        var container = new AtkResNode { Width = 250 };
        var background = new AtkImageNode { Width = 300 };
        var title = new AtkTextNode { Width = 110 };
        ReadOnlySpan<nint> nodes = [(nint)(&container), (nint)(&background)];
        var layout = NativeTextWidthReflow.TryGrow(&title, 220, container.Width, nodes);
        Assert.NotNull(layout);
        Assert.Equal(220, title.Width);
        Assert.Equal(250, container.Width);
        Assert.Equal(300, background.Width);
        Assert.Equal(1, writes);
        Assert.True(layout.TryReapply(&title, nodes, reuse: true));
        Assert.Equal(1, writes);
        Assert.False(layout.TryReapply(&title, nodes, reuse: false));
        Assert.Equal(110, title.Width);
        Assert.Equal(2, writes);
    }

    /// <summary>Rebinding a child that already inherited the parent width must not apply growth again.</summary>
    [Fact]
    public unsafe void ScenarioTree_RebuiltBackgroundCanInheritTheExpandedWidth()
    {
        var container = new AtkResNode { Width = 250 };
        var background = new AtkImageNode { Width = 300 };
        var title = new AtkTextNode { Width = 250 };
        var layout = NativeTextWidthReflow.TryGrow(&title, 310, 250, [(nint)(&container), (nint)(&background)]);
        Assert.NotNull(layout);
        var replacement = new AtkImageNode { Width = 360 };
        ReadOnlySpan<nint> nodes = [(nint)(&container), (nint)(&replacement)];
        Assert.True(layout.TryReapply(&title, nodes, reuse: true));
        Assert.Equal(310, container.Width);
        Assert.Equal(360, replacement.Width);
        Assert.Equal(310, title.Width);
        Assert.Equal(3, writes);

        // The game adjusted the new background again. Neither its new size nor the retired node is ours.
        replacement.Width = 333;
        Assert.False(layout.TryReapply(&title, nodes, reuse: false));
        Assert.Equal(333, replacement.Width);
        Assert.Equal(360, background.Width);
        Assert.Equal(250, container.Width);
        Assert.Equal(250, title.Width);
        Assert.Equal(5, writes);
    }

    /// <summary>Replays the captured title, repeated draws, teleport and transitions between native and hover modes.</summary>
    /// <returns>The hosted DalaMock session lifetime.</returns>
    [Fact]
    public unsafe Task ScenarioTree_ReusesQuestTitleAndRepairsOnlyResetFieldsAfterTeleport() =>
        this.RunScenarioTreeAsync(this.CheckScenarioTreeUpdates);

    /// <summary>Checks original text restoration on disable and unload when the game rebuilds the HUD.</summary>
    /// <returns>The hosted DalaMock session lifetime.</returns>
    [Fact]
    public unsafe Task ScenarioTree_DisableAndUnloadRestoreOnlyOwnedTitlesAndWidths() =>
        this.RunScenarioTreeAsync(CheckScenarioTreeCleanup);

    /// <summary>Provides a canonical quest from the hosted game's Lumina data.</summary>
    /// <param name="check">The synchronous replay to run with that quest.</param>
    /// <returns>The hosted DalaMock session lifetime.</returns>
    private async Task RunScenarioTreeAsync(ScenarioTreeCheck check)
    {
        using var fixture = PreviewOwnedHostedSessionFixture.Create();
        await using var session = await HostedPreviewPluginSessionFactory.StartAsync(fixture.Options);
        var capture = new QuestProgressCapture(69966, 3, ClientLanguage.English);
        Assert.True(QuestProgressResolver.TryResolveQuestProgress(capture, CancellationToken.None, out var progress));
        Assert.Equal(Title, progress.QuestName);
        Assert.False(QuestProgressResolver.TryGetCachedQuestProgress(capture with { ClientLanguage = ClientLanguage.French }, out _));
        Assert.False(QuestProgressResolver.TryGetCachedQuestProgress(capture with { QuestSequence = 4 }, out _));
        this.ReplayScenarioTree(progress, check);
    }

    /// <summary>Uses native stubs only inside the synchronous replay, after the host has supplied the quest.</summary>
    /// <param name="progress">The captured Lumina quest snapshot.</param>
    /// <param name="check">The replay that owns the HUD assertions.</param>
    private unsafe void ReplayScenarioTree(QuestProgressSnapshot progress, ScenarioTreeCheck check)
    {
        var getButton = AtkUnitBase.Addresses.GetComponentByNodeId.Value;
        var isVisible = AtkResNode.Addresses.IsVisible.Value;
        var setTitle = AtkTextNode.Addresses.SetText.Value;
        var getSequence = QuestManager.Addresses.GetQuestSequence.Value;
        try
        {
            AtkUnitBase.Addresses.GetComponentByNodeId.Value =
                (nint)(delegate* unmanaged<AtkUnitBase*, uint, AtkComponentBase*>)&ReadButton;
            AtkResNode.Addresses.IsVisible.Value = (nint)(delegate* unmanaged<AtkResNode*, byte>)&ReadVisible;
            AtkTextNode.Addresses.SetText.Value = (nint)(delegate* unmanaged<AtkTextNode*, byte*, void>)&WriteTitle;
            QuestManager.Addresses.GetQuestSequence.Value = (nint)(delegate* unmanaged<ushort, byte>)&ReadSequence;
            titleWrites = 0;
            sequenceReads = 0;
            this.WithScenarioTree(progress, check);
        }
        finally
        {
            AtkUnitBase.Addresses.GetComponentByNodeId.Value = getButton;
            AtkResNode.Addresses.IsVisible.Value = isVisible;
            AtkTextNode.Addresses.SetText.Value = setTitle;
            QuestManager.Addresses.GetQuestSequence.Value = getSequence;
        }
    }

    /// <summary>Checks the full source, rendered title, measured widths, callback costs and restoration.</summary>
    /// <param name="progress">The captured Lumina quest snapshot.</param>
    /// <param name="check">The replay that owns the HUD assertions.</param>
    private unsafe void WithScenarioTree(QuestProgressSnapshot progress, ScenarioTreeCheck check)
    {
        var config = new Config
        {
            Lang = 28,
            TranslateScenarioTree = true,
            ScenarioTreeTranslationDisplayMode = JournalTranslationDisplayMode.NativeUiTranslation,
            ShowQuestProgressNotifications = false,
        };
        var cache = new QuestPlateRuntimeCache();
        var target = RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(config.Lang);
        var scope = new TranslationReuseScope("en", target, config.ChosenTransEngine, config.TranslateAlreadyTranslatedTexts);
        var row = QuestCanonicalData.Create(progress, PluginEntry.GetGameVersion()!)
            .ToQuestPlate("en", target, config.ChosenTransEngine, DateTime.UtcNow);
        row.TranslatedQuestName = Translation;
        var cacheKey = QuestPlateRuntimeCache.CreateKey(row, scope);
        Assert.True(cache.Publish(cacheKey, cache.Generation, row));
        var handler = new ScenarioTreeHandler(new QuestAddonHandlerDependencies
        {
            Config = config,
            TranslationService = null!,
            DisableTranslationAccordingToState = () => false,
            NormalizeText = value => value,
            FindQuestPlateCacheFirst = (probe, source) =>
            {
                this.reads++;
                var lookup = new TranslationReuseScope(
                    source.PersistenceCode, probe.TranslationLang!, probe.TranslationEngine, config.TranslateAlreadyTranslatedTexts);
                return cache.TryGet(probe, lookup, out var found) ? found : null;
            },
            FindQuestPlateByName = _ => throw new InvalidOperationException("Unexpected lookup by visible text."),
            FindQuestPlate = _ => throw new InvalidOperationException("Unexpected second quest lookup."),
            RequestAcceptedQuestPrefetch = (id, _) =>
            {
                Assert.Equal(69966u, id);
                this.requests++;
            },
            RegisterTranslatedHoverTooltipTextNode = (_, _, source, translated, ready, swap, _, _) =>
            {
                Assert.Equal(Title, source);
                Assert.Equal(Translation, translated);
                Assert.True(ready);
                Assert.Equal(config.ScenarioTreeTranslationDisplayMode ==
                    JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips && !config.OverlayOnlyLanguage, swap);
                this.hoverCalls++;
            },
            RemoveHoverTooltipByPrefix = _ => { },
            RegisterTranslatedHoverTooltipAddon = null!,
            RegisterTranslatedHoverTooltipResNode = null!,
            RegisterTranslatedHoverTooltipBounds = null!,
            RegisterTranslatedHoverTooltipTextNodeBounds = null!,
            LogPopupBodyHoverGeometryDecision = null!,
            FindQuestPopupText = null!,
            InsertQuestPlate = null!,
            InsertQuestPopupTextAsync = null!,
            UpdateQuestPlate = null!,
            UpdateQuestPlateGameVersion = null!,
            TryGetQueuedTranslation = null!,
            QueueTranslation = null!,
            QueueTranslationBatch = null!,
        });

        var agent = new AgentScenarioTree.AgentScenarioTreeData();
        agent.MainScenarioQuestIds[0] = 4430;
        var owner = new AtkComponentNode { NodeId = 13, Width = 340 };
        var slot = new AtkResNode { NodeId = 5, Type = NodeType.Res, Width = 250 };
        var background = new AtkImageNode { NodeId = 7, Type = NodeType.Image, Width = 300 };
        var hit = new AtkCollisionNode { NodeId = 8, Type = NodeType.Collision, Width = 318 };
        var title = new AtkTextNode
        {
            NodeId = 6, Type = NodeType.Text, Width = 250, Height = 18, FontSize = 14,
            TextFlags = TextFlags.Edge | TextFlags.Ellipsis, NodeFlags = NodeFlags.Visible, ParentNode = &slot,
        };
        byte* buffer = stackalloc byte[256];
        title.NodeText.StringPtr = buffer;
        title.NodeText.BufSize = 256;
        SetVisibleTitle(&title, ClippedTitle);
        var nodes = stackalloc AtkResNode*[] { (AtkResNode*)&hit, (AtkResNode*)&background, &slot, (AtkResNode*)&title };
        var button = new AtkComponentBase { OwnerNode = &owner };
        button.UldManager.NodeList = nodes;
        button.UldManager.NodeListCount = 4;
        button.UldManager.RootNode = (AtkResNode*)&hit;
        owner.Component = &button;
        var rootNodes = stackalloc AtkResNode*[] { (AtkResNode*)&owner };
        var values = stackalloc AtkValue[8];
        byte* original = stackalloc byte[80];
        var length = Encoding.UTF8.GetBytes(Title, new Span<byte>(original, 80));
        original[length] = 0;
        values[7] = new AtkValue { Type = AtkValueType.ConstString, String = original };
        var addon = new AtkUnitBase { IsVisible = true, AtkValues = values, AtkValuesCount = 8 };
        addon.UldManager.NodeList = rootNodes;
        addon.UldManager.NodeListCount = 1;
        measuredWidth = 310;

        Assert.True(Draw(handler, &addon, &agent, 0));
        Assert.Equal(Translation, title.NodeText.ToString());
        Assert.Equal(Title, values[7].String.ToString());
        Assert.Equal(TextFlags.Edge, measurementFlags);
        Assert.Equal(TextFlags.Edge | TextFlags.Ellipsis, title.TextFlags);
        Assert.Equal(400, owner.Width);
        Assert.Equal(310, slot.Width);
        Assert.Equal(310, title.Width);
        Assert.Equal(360, background.Width);
        Assert.Equal(378, hit.Width);
        Assert.Equal(5, writes);
        Assert.Equal(1, titleWrites);

        check(handler, config, &addon, &agent, &title, &button);
    }

    /// <summary>Checks stable frames, changes to individual HUD fields, hover and cache misses.</summary>
    private unsafe void CheckScenarioTreeUpdates(
        ScenarioTreeHandler handler,
        Config config,
        AtkUnitBase* addon,
        AgentScenarioTree.AgentScenarioTreeData* agent,
        AtkTextNode* title,
        AtkComponentBase* button)
    {
        var background = button->UldManager.NodeList[1];
        var slot = button->UldManager.NodeList[2];
        var inspections = 0;
        componentReads = 0;
        for (var i = 1; i <= 1000; i++)
        {
            if (Draw(handler, addon, agent, i * 10))
            {
                inspections++;
            }
        }

        Assert.Equal(40, inspections);
        Assert.Equal(160, componentReads);
        Assert.Equal(1, this.reads);
        Assert.Equal(1, sequenceReads);
        Assert.Equal(1, measurements);
        Assert.Equal(5, writes);
        Assert.Equal(1, titleWrites);
        Assert.Equal(0, this.requests);
        Assert.Equal(0, this.hoverCalls);

        // The game can reset just one field without changing the slot or emitting an event.
        background->Width = 300;
        Assert.False(Draw(handler, addon, agent, 10249));
        Assert.True(Draw(handler, addon, agent, 10250));
        Assert.Equal(360, background->Width);
        Assert.Equal(6, writes);
        Assert.Equal(1, titleWrites);

        var lifecycle = new ScenarioAddonLifecycle();
        var listeners = handler.GetEventHandlers();
        foreach (var evt in new[] { AddonEvent.PreRefresh, AddonEvent.PreRequestedUpdate })
        {
            lifecycle.RegisterListener(evt, "ScenarioTree", listeners[evt]);
            Assert.Equal(1, lifecycle.Raise(evt, "ScenarioTree"));
        }

        title->Width = 250;
        slot->Width = 250;
        SetVisibleTitle(title, ClippedTitle);
        Assert.True(Draw(handler, addon, agent, 10251));
        Assert.False(Draw(handler, addon, agent, 10252));
        Assert.Equal(Translation, title->NodeText.ToString());
        Assert.Equal(310, slot->Width);
        Assert.Equal(310, title->Width);
        Assert.Equal(8, writes);
        Assert.Equal(2, titleWrites);
        Assert.Equal(1, measurements);
        Assert.Equal(1, this.reads);

        // Even a burst of both lifecycle notifications before a draw only checks the live label once.
        componentReads = 0;
        for (var i = 0; i < 1000; i++)
        {
            lifecycle.Raise(AddonEvent.PreRefresh, "ScenarioTree");
            lifecycle.Raise(AddonEvent.PreRequestedUpdate, "ScenarioTree");
        }

        Assert.False(Draw(handler, addon, agent, 10252));
        Assert.Equal(1, componentReads);
        Assert.Equal(1, sequenceReads);
        Assert.Equal(1, this.reads);
        Assert.Equal(1, measurements);
        Assert.Equal(0, this.requests);
        Assert.Equal(8, writes);
        Assert.Equal(2, titleWrites);

        config.ScenarioTreeTranslationDisplayMode = JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips;
        Assert.True(Draw(handler, addon, agent, 10253));
        Assert.Equal(1, this.hoverCalls);
        Assert.Equal(Translation, title->NodeText.ToString());
        Assert.True(Draw(handler, addon, agent, 10503));
        Assert.Equal(1, this.hoverCalls);
        title->ScreenX = 40;
        Assert.True(Draw(handler, addon, agent, 10753));
        Assert.Equal(2, this.hoverCalls);
        config.OverlayOnlyLanguage = true;
        Assert.True(Draw(handler, addon, agent, 10754));
        Assert.Equal(Title, title->NodeText.ToString());
        Assert.Equal(340, button->OwnerNode->Width);
        Assert.Equal(250, title->Width);
        Assert.Equal(250, slot->Width);
        Assert.Equal(300, background->Width);
        Assert.Equal(318, button->UldManager.RootNode->Width);
        Assert.Equal(3, this.hoverCalls);
        Assert.Equal(13, writes);
        Assert.Equal(3, titleWrites);
        Assert.Equal(1, this.reads);
        Assert.True(Draw(handler, addon, agent, 11004));
        Assert.Equal(3, this.hoverCalls);
        Assert.Equal(13, writes);
        Assert.Equal(3, titleWrites);

        config.OverlayOnlyLanguage = false;
        config.Lang = 29;
        Assert.True(Draw(handler, addon, agent, 11005));
        Assert.Equal(2, this.reads);
        Assert.Equal(1, this.requests);
        Assert.Equal(Title, title->NodeText.ToString());
        Assert.Equal(1, lifecycle.Raise(AddonEvent.PreRequestedUpdate, "ScenarioTree"));
        Assert.False(Draw(handler, addon, agent, 13004));
        Assert.True(Draw(handler, addon, agent, 13005));
        Assert.Equal(3, this.reads);
        Assert.Equal(1, this.requests);
        Assert.Equal(3, titleWrites);
    }

    /// <summary>Replays disabling translation, a partial HUD rebuild, and unload before the next draw.</summary>
    private static unsafe void CheckScenarioTreeCleanup(
        ScenarioTreeHandler handler,
        Config config,
        AtkUnitBase* addon,
        AgentScenarioTree.AgentScenarioTreeData* agent,
        AtkTextNode* title,
        AtkComponentBase* button)
    {
        var originalGameGui = PluginEntry.GameGuiInterface;
        var gameGui = new ScenarioGameGui();
        gameGui.RegisterAddon("ScenarioTree", (nint)addon);
        PluginEntry.GameGuiInterface = gameGui;
        try
        {
            var before = titleWrites;
            SetVisibleTitle(title, ClippedTitle);
            config.TranslateScenarioTree = false;
            Assert.False(Draw(handler, addon, agent, 13007));
            Assert.Equal(Title, title->NodeText.ToString());
            Assert.Equal(250, title->Width);
            Assert.Equal(340, button->OwnerNode->Width);
            Assert.Equal(before + 1, titleWrites);

            config.TranslateScenarioTree = true;
            Assert.True(Draw(handler, addon, agent, 13008));
            Assert.Equal(Translation, title->NodeText.ToString());
            var otherBackground = new AtkImageNode { NodeId = 7, Type = NodeType.Image, Width = 300 };
            var oldBackground = button->UldManager.NodeList[1];
            button->UldManager.NodeList[1] = (AtkResNode*)&otherBackground;
            oldBackground->Width = 123;
            var baseline = writes;
            Assert.True(Draw(handler, addon, agent, 13258));
            Assert.Equal(360, otherBackground.Width);
            Assert.Equal(123, oldBackground->Width);
            Assert.Equal(400, button->OwnerNode->Width);
            Assert.Equal(310, title->Width);
            Assert.Equal(baseline + 1, writes);

            // A replacement label can inherit the translated text even before the next PreDraw.
            var replacement = *title;
            byte* buffer = stackalloc byte[256];
            replacement.NodeText.StringPtr = buffer;
            replacement.Width = 250;
            SetVisibleTitle(&replacement, "Um passado que ainda não se concretiz…");
            button->UldManager.NodeList[3] = (AtkResNode*)&replacement;
            PluginEntry.RestoreMutatedAddonHandlers([("ScenarioTree", handler)]);
            Assert.Equal(Title, replacement.NodeText.ToString());
            Assert.Equal(Translation, title->NodeText.ToString());
            Assert.Equal(340, button->OwnerNode->Width);
            Assert.Equal(300, otherBackground.Width);
            Assert.Equal(250, button->UldManager.NodeList[2]->Width);
            Assert.Equal(318, button->UldManager.RootNode->Width);
            Assert.Equal(before + 3, titleWrites);
            handler.OnPluginUnload();
            Assert.Equal(before + 3, titleWrites);

            Assert.True(Draw(handler, addon, agent, 13259));
            Assert.Equal(Translation, replacement.NodeText.ToString());
            SetVisibleTitle(&replacement, "A different quest");
            handler.OnPluginUnload();
            Assert.Equal("A different quest", replacement.NodeText.ToString());
            Assert.Equal(250, replacement.Width);
            Assert.Equal(340, button->OwnerNode->Width);
            Assert.Equal(before + 4, titleWrites);

            // A matching prefix is insufficient when the slot now belongs to another quest.
            SetVisibleTitle(&replacement, Title);
            Assert.True(Draw(handler, addon, agent, 13260));
            var originalSlot = addon->AtkValues[7];
            byte* otherQuest = stackalloc byte[32];
            "A different quest\0"u8.CopyTo(new Span<byte>(otherQuest, 32));
            addon->AtkValues[7] = new AtkValue { Type = AtkValueType.ConstString, String = otherQuest };
            SetVisibleTitle(&replacement, "Um passado...");
            handler.OnPluginUnload();
            Assert.Equal("Um passado...", replacement.NodeText.ToString());
            Assert.Equal("A different quest", addon->AtkValues[7].String.ToString());
            Assert.Equal(250, replacement.Width);
            Assert.Equal(before + 5, titleWrites);

            // A new instance must not be touched just because it displays the same title.
            addon->AtkValues[7] = originalSlot;
            SetVisibleTitle(&replacement, Title);
            Assert.True(Draw(handler, addon, agent, 13261));
            Assert.Equal(Translation, replacement.NodeText.ToString());
            var otherAddon = *addon;
            gameGui.RegisterAddon("ScenarioTree", (nint)(&otherAddon));
            var beforeOwnerChange = writes;
            handler.OnPluginUnload();
            Assert.Equal(before + 6, titleWrites);
            Assert.Equal(beforeOwnerChange, writes);
            Assert.Equal(Translation, replacement.NodeText.ToString());
        }
        finally
        {
            PluginEntry.GameGuiInterface = originalGameGui;
        }
    }

    /// <summary>Drives the same scheduling gate as PreDraw using a monotonic test clock.</summary>
    private static unsafe bool Draw(
        ScenarioTreeHandler handler, AtkUnitBase* addon, AgentScenarioTree.AgentScenarioTreeData* agent, long now)
    {
        if (!handler.ShouldRefreshScenarioTree(addon, ClientLanguage.English, now))
        {
            return false;
        }

        handler.RefreshScenarioTree(addon, agent, new SourceClientLanguage("en", "en"), now);
        return true;
    }

    /// <summary>Reads the actual button from the synthetic HUD instance.</summary>
    [UnmanagedCallersOnly]
    private static unsafe AtkComponentBase* ReadButton(AtkUnitBase* addon, uint nodeId)
    {
        var node = (AtkComponentNode*)addon->UldManager.NodeList[0];
        return node->NodeId == nodeId ? node->Component : null;
    }

    /// <summary>Tests the live visibility flag.</summary>
    [UnmanagedCallersOnly]
    private static unsafe byte ReadVisible(AtkResNode* node) => (byte)((node->NodeFlags & NodeFlags.Visible) != 0 ? 1 : 0);

    /// <summary>Reproduces the live sequence recorded for quest 69966.</summary>
    [UnmanagedCallersOnly]
    private static byte ReadSequence(ushort id)
    {
        sequenceReads++;
        return (byte)(id == 4430 ? 3 : 0);
    }

    /// <summary>Records the actual replacement supplied to the native setter.</summary>
    [UnmanagedCallersOnly]
    private static unsafe void WriteTitle(AtkTextNode* node, byte* text)
    {
        titleWrites++;
        var bytes = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(text);
        if (bytes.Length < node->NodeText.BufSize)
        {
            bytes.CopyTo(new Span<byte>(node->NodeText.StringPtr.Value, bytes.Length));
            node->NodeText.StringPtr.Value[bytes.Length] = 0;
            node->NodeText.BufUsed = bytes.Length + 1;
        }
    }

    /// <summary>Simulates an assignment by the game, independent of the plugin's setter count.</summary>
    private static unsafe void SetVisibleTitle(AtkTextNode* node, string text)
    {
        var destination = new Span<byte>(node->NodeText.StringPtr.Value, (int)node->NodeText.BufSize);
        var size = Encoding.UTF8.GetBytes(text, destination);
        destination[size] = 0;
        node->NodeText.BufUsed = size + 1;
    }
}

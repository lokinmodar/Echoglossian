// <copyright file="NativeHudLayoutTests.JournalDetail.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using Dalamud.Game;

using Echoglossian.EFCoreSqlite.Models.Journal;
using Echoglossian.Mock.Hosting;
using Echoglossian.Mock.Scenarios;
using Echoglossian.NativeUI.AddonHandlers.Quest;
using Echoglossian.NativeUI.Helpers;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

using Xunit;

using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Mock.Tests;

/// <summary>Replays the scrolled JournalDetail panel from the quest 66974 probe.</summary>
public sealed partial class NativeHudLayoutTests
{
    private const string JournalTitle = "O Negócio do Noivado";
    private const string Description = "Se as deduções do Inspetor Briardien estiverem corretas...";
    private const string Objective = "Localize a Lâmina de Bronze desaparecida.";
    private const string FirstSummary = "Diário do Inspetor";
    private const string SecondSummary = "Seu interrogatório de Guguremu";
    private static int scrollBindings;
    private string? titleHover;
    private string? bodyHover;
    private Vector2 bodyTop;
    private Vector2 bodyBottom;

    /// <summary>Uses the same canonical quest row as the tracker across native, swap and tooltip modes.</summary>
    [Fact]
    public async Task JournalDetail_ScrolledQuestUsesSharedRowsInAllModes()
    {
        using var fixture = PreviewOwnedHostedSessionFixture.Create();
        await using var session = await HostedPreviewPluginSessionFactory.StartAsync(fixture.Options);
        var capture = new QuestProgressCapture(66974, 3, ClientLanguage.English);
        Assert.True(QuestProgressResolver.TryResolveQuestProgress(capture, CancellationToken.None, out var progress));
        Assert.Equal("The Business of Betrothal", progress.QuestName);
        Assert.StartsWith("If Inspector Briardien", progress.QuestSeqTexts[3].Text);
        Assert.Equal("Track down the missing Brass Blade.", progress.QuestSteps[2].Text);
        this.WithJournalStubs(() => this.ReplayJournal(progress, pending: false));
    }

    /// <summary>Delays cache publication and checks cleanup on disable, reuse and unload.</summary>
    [Fact]
    public async Task JournalDetail_DelayedRowsRestoreOnlyOwnedTextAndLayout()
    {
        using var fixture = PreviewOwnedHostedSessionFixture.Create();
        await using var session = await HostedPreviewPluginSessionFactory.StartAsync(fixture.Options);
        Assert.True(QuestProgressResolver.TryResolveQuestProgress(
            new QuestProgressCapture(66974, 3, ClientLanguage.English), CancellationToken.None, out var progress));
        this.WithJournalStubs(() => this.ReplayJournal(progress, pending: true));
    }

    /// <summary>Reuses the same native rows for two quests, as in the December 19 probe.</summary>
    [Fact]
    public async Task JournalDetail_ReusedCanvasIgnoresRetiredRows()
    {
        using var fixture = PreviewOwnedHostedSessionFixture.Create();
        await using var session = await HostedPreviewPluginSessionFactory.StartAsync(fixture.Options);
        Assert.True(QuestProgressResolver.TryResolveQuestProgress(
            new QuestProgressCapture(69431, 4, ClientLanguage.English), CancellationToken.None, out var sapphire));
        Assert.True(QuestProgressResolver.TryResolveQuestProgress(
            new QuestProgressCapture(69495, 2, ClientLanguage.English), CancellationToken.None, out var friendship));
        Assert.Equal("Sleep Now in Sapphire", sapphire.QuestName);
        Assert.Equal("Speak with Gaius again.", sapphire.QuestSteps[3].Text);
        Assert.StartsWith("You discuss the latest findings", sapphire.QuestSeqTexts[3].Text);
        Assert.Equal("Speak with Lycelle.", friendship.QuestSteps[2].Text);
        this.WithJournalStubs(() => this.ReplaySelections(sapphire, friendship));
    }

    /// <summary>Replays 64 units of growth, including the last scroll position observed for quest 67011.</summary>
    [Theory]
    [InlineData(1093, 655, 719)]
    [InlineData(375, 0, 1)]
    [InlineData(374, 0, 0)]
    public void JournalDetail_ScrollRangeFollowsReflowAndRedraw(ushort height, int originalLimit, int translatedLimit)
    {
        this.WithJournalStubs(() => ReplayScrollRange(height, originalLimit, translatedLimit));
    }

    /// <summary>Drives the actual flow helper with a dragged thumb, a native redraw and a restore.</summary>
    private static unsafe void ReplayScrollRange(ushort height, int originalLimit, int translatedLimit)
    {
        var flow = new JournalDetailNativeBodyFlowHelper();
        var viewport = new AtkResNode { NodeId = 40, Height = 438 };
        var collision = new AtkCollisionNode { NodeId = 47, ParentNode = &viewport, Height = 438 };
        var canvas = new AtkResNode { NodeId = 43, ParentNode = &viewport, Height = height, Y = -originalLimit };
        var body = new AtkResNode { NodeId = 5, ParentNode = &canvas, Height = (ushort)(height - 29) };
        var text = new AtkTextNode { NodeId = 8, ParentNode = &body, Height = (ushort)(body.Height + 64) };
        var footer = new AtkResNode { NodeId = 53, ParentNode = &canvas, Y = body.Height, Height = 29 };
        var scroll = new AtkComponentScrollBar
        {
            ContentNode = &canvas, ContentCollisionNode = &collision, IsVertical = true, IsBeingDragged = true,
            ScrollPosition = originalLimit, PendingScrollPosition = originalLimit,
            ScrollMaxPosition = originalLimit, ContentNodeOffScreenLength = (short)originalLimit,
        };
        flow.Apply(&canvas, &text, [], [], &footer, &scroll);
        Assert.Equal(height + 64, canvas.Height);
        Assert.Equal(0, scrollBindings);
        Assert.Equal(originalLimit, scroll.ScrollMaxPosition);
        scroll.IsBeingDragged = false;
        flow.Synchronize(&canvas, &text, [], [], &footer, &scroll, restore: false);
        Assert.Equal(originalLimit, scroll.ScrollPosition);
        Assert.Equal(-originalLimit, canvas.Y);
        Assert.Equal(translatedLimit, scroll.ScrollMaxPosition);
        Assert.Equal(translatedLimit > 0 ? 1 : 0, scrollBindings);

        // The game can reset the binding independently of the translated text.
        scroll.ScrollMaxPosition = originalLimit;
        scroll.ContentNodeOffScreenLength = (short)originalLimit;
        flow.Synchronize(&canvas, &text, [], [], &footer, &scroll, restore: false);
        Assert.Equal(translatedLimit, scroll.ContentNodeOffScreenLength);
        scroll.SetScrollPosition(translatedLimit);
        Assert.Equal(438, canvas.Y + footer.Y + footer.Height);
        Assert.Equal(438, viewport.Height);
        Assert.Equal(438, collision.Height);
        flow.Synchronize(&canvas, &text, [], [], &footer, &scroll, restore: true);
        Assert.Equal(height, canvas.Height);
        Assert.Equal(originalLimit, scroll.ContentNodeOffScreenLength);
        Assert.Equal(originalLimit, scroll.PendingScrollPosition);
        Assert.Equal(-originalLimit, canvas.Y);
        Assert.Equal(translatedLimit > 0 ? 3 : 0, scrollBindings);
    }

    /// <summary>Installs renderer calls for this synchronous replay in the serial Mock assembly.</summary>
    private unsafe void WithJournalStubs(Action replay)
    {
        var gameGui = PluginEntry.GameGuiInterface;
        var find = AtkUnitBase.Addresses.GetNodeById.Value;
        var set = AtkTextNode.Addresses.SetText.Value;
        var resize = AtkTextNode.Addresses.ResizeNodeForCurrentText.Value;
        var width = AtkResNode.Addresses.GetWidth.Value;
        var height = AtkResNode.Addresses.GetHeight.Value;
        var setHeight = AtkResNode.Addresses.SetHeight.Value;
        var setY = AtkResNode.Addresses.SetYFloat.Value;
        var setContent = AtkComponentScrollBar.Addresses.SetContentNode.Value;
        var setPosition = AtkComponentScrollBar.Addresses.SetScrollPosition.Value;
        var sequence = QuestManager.Addresses.GetQuestSequence.Value;
        try
        {
            AtkUnitBase.Addresses.GetNodeById.Value = (nint)(delegate* unmanaged<AtkUnitBase*, uint, AtkResNode*>)&JournalNode;
            AtkResNode.Addresses.IsVisible.Value = (nint)(delegate* unmanaged<AtkResNode*, byte>)&ReadVisible;
            AtkTextNode.Addresses.SetText.Value = (nint)(delegate* unmanaged<AtkTextNode*, byte*, void>)&WriteTitle;
            AtkTextNode.Addresses.ResizeNodeForCurrentText.Value = (nint)(delegate* unmanaged<AtkTextNode*, void>)&ResizeJournalText;
            AtkResNode.Addresses.GetWidth.Value = (nint)(delegate* unmanaged<AtkResNode*, ushort>)&JournalWidth;
            AtkResNode.Addresses.GetHeight.Value = (nint)(delegate* unmanaged<AtkResNode*, ushort>)&JournalHeight;
            AtkResNode.Addresses.SetHeight.Value = (nint)(delegate* unmanaged<AtkResNode*, ushort, void>)&JournalSetHeight;
            AtkResNode.Addresses.SetYFloat.Value = (nint)(delegate* unmanaged<AtkResNode*, float, void>)&JournalSetY;
            AtkComponentScrollBar.Addresses.SetContentNode.Value =
                (nint)(delegate* unmanaged<AtkComponentScrollBar*, AtkResNode*, AtkCollisionNode*, ushort, void>)&JournalBindContent;
            AtkComponentScrollBar.Addresses.SetScrollPosition.Value =
                (nint)(delegate* unmanaged<AtkComponentScrollBar*, int, byte, byte, void>)&JournalSetScrollPosition;
            scrollBindings = 0;
            QuestManager.Addresses.GetQuestSequence.Value = (nint)(delegate* unmanaged<ushort, byte>)&JournalSequence;
            titleWrites = 0;
            sequenceReads = 0;
            replay();
        }
        finally
        {
            PluginEntry.GameGuiInterface = gameGui;
            AtkUnitBase.Addresses.GetNodeById.Value = find;
            AtkTextNode.Addresses.SetText.Value = set;
            AtkTextNode.Addresses.ResizeNodeForCurrentText.Value = resize;
            AtkResNode.Addresses.GetWidth.Value = width;
            AtkResNode.Addresses.GetHeight.Value = height;
            AtkResNode.Addresses.SetHeight.Value = setHeight;
            AtkResNode.Addresses.SetYFloat.Value = setY;
            AtkComponentScrollBar.Addresses.SetContentNode.Value = setContent;
            AtkComponentScrollBar.Addresses.SetScrollPosition.Value = setPosition;
            QuestManager.Addresses.GetQuestSequence.Value = sequence;
        }
    }

    /// <summary>Publishes only the active SEQ, TODO and two journal entries to the shared quest cache.</summary>
    private unsafe void ReplayJournal(QuestProgressSnapshot progress, bool pending)
    {
        var config = new Config
        {
            Lang = 28,
            TranslateJournalDetail = true,
            JournalDetailTranslationDisplayMode = pending
                ? JournalTranslationDisplayMode.NativeUiTranslation
                : JournalTranslationDisplayMode.TooltipTranslation,
        };
        var cache = new QuestPlateRuntimeCache();
        var target = RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(config.Lang);
        var scope = new TranslationReuseScope("en", target, config.ChosenTransEngine, config.TranslateAlreadyTranslatedTexts);
        var plate = QuestCanonicalData.Create(progress, PluginEntry.GetGameVersion()!)
            .ToQuestPlate("en", target, config.ChosenTransEngine, DateTime.UtcNow);
        plate.TranslatedQuestName = JournalTitle;
        var seq = progress.QuestSeqTexts;
        var todo = progress.QuestSteps[2];
        plate.SetTranslatedSummaryText(seq[1].KeyText, seq[1].Text, FirstSummary);
        plate.SetTranslatedSummaryText(seq[3].KeyText, seq[3].Text, Description);
        plate.SetTranslatedObjectiveText(todo.KeyText, todo.Text, Objective);
        var partialPlate = plate.Clone();
        plate.SetTranslatedSummaryText(seq[2].KeyText, seq[2].Text, SecondSummary);
        var key = QuestPlateRuntimeCache.CreateKey(plate, scope);
        if (!pending)
        {
            Assert.True(cache.Publish(key, cache.Generation, plate));
        }

        var handler = this.CreateJournalHandler(config, cache, scope, key);

        // The panel clips entire section wrappers, but the child text remains populated.
        var viewport = new AtkResNode { NodeId = 40, Width = 480, Height = 438, ScreenX = 776, ScreenY = 393 };
        var canvas = new AtkComponentNode
        {
            NodeId = 43, Type = (NodeType)1010, NodeFlags = NodeFlags.Visible, ParentNode = &viewport,
            Width = 394, Height = 1255, Y = -817, ScreenY = -955,
        };
        var descriptionBox = new AtkResNode { NodeId = 5, Y = 192, Height = 257, ParentNode = (AtkResNode*)&canvas };
        var objectiveBox = new AtkResNode { NodeId = 9, Y = 449, Height = 59, ParentNode = (AtkResNode*)&canvas };
        var summaryBox = new AtkResNode { NodeId = 49, Y = 508, Height = 718, ParentNode = (AtkResNode*)&canvas };
        var footer = new AtkResNode { NodeId = 53, Y = 1226, Height = 29, ParentNode = (AtkResNode*)&canvas };
        var completedBox = new AtkResNode { NodeId = 44, ParentNode = &viewport };
        var objectiveRow = new AtkComponentNode { NodeId = 12, Type = (NodeType)1017, ParentNode = &objectiveBox, Y = 38, Height = 18 };
        var first = new AtkComponentNode { NodeId = 52, Type = (NodeType)1009, ParentNode = &summaryBox, Y = 28, Height = 110, Width = 390 };
        var second = new AtkComponentNode
        {
            NodeId = 520701, Type = (NodeType)1009, ParentNode = &summaryBox, Y = 469, Height = 110, Width = 390, NodeFlags = NodeFlags.Visible,
        };
        // A retained clone is between the second row's original and translated
        // positions. Moving the active row past it must not trigger a new lookup.
        var retired = new AtkComponentNode
        {
            NodeId = 520702, Type = (NodeType)1009, ParentNode = &summaryBox, Y = 471, Height = 110, Width = 390,
        };
        first.NextSiblingNode = (AtkResNode*)&second;
        second.NextSiblingNode = (AtkResNode*)&retired;
        var buffers = stackalloc byte[7 * 4096];
        var title = JournalText(38, null, buffers, progress.QuestName);
        var message = seq[3].Text.Replace("then the", "then \u0002\u0010\u0001\u0003the", StringComparison.Ordinal);
        var description = JournalText(8, &descriptionBox, buffers + 4096, message);
        description.Y = 34;
        var objective = JournalText(3, (AtkResNode*)&objectiveRow, buffers + 8192, todo.Text);
        objective.Y = 2;
        var summary1 = JournalText(2, (AtkResNode*)&first, buffers + 12288, seq[1].Text);
        var wrappedSummary = seq[2].Text.Replace("─Consulting", "─\u0002\u0010\u0001\u0003Consulting", StringComparison.Ordinal);
        Assert.NotEqual(seq[2].Text, wrappedSummary);
        var summary2 = JournalText(2, (AtkResNode*)&second, buffers + 16384, wrappedSummary);
        var completed = JournalText(46, &completedBox, buffers + 20480, message);
        var oldSummary = JournalText(2, (AtkResNode*)&retired, buffers + 24576, "For all Lady Laniaitte's disdain...");
        var objectiveList = stackalloc AtkResNode*[] { (AtkResNode*)&objective };
        var firstList = stackalloc AtkResNode*[] { (AtkResNode*)&summary1 };
        var secondList = stackalloc AtkResNode*[] { (AtkResNode*)&summary2 };
        var retiredList = stackalloc AtkResNode*[] { (AtkResNode*)&oldSummary };
        var objectiveComponent = JournalComponent(&objectiveRow, objectiveList, 1);
        var firstComponent = JournalComponent(&first, firstList, 1);
        var secondComponent = JournalComponent(&second, secondList, 1);
        var retiredComponent = JournalComponent(&retired, retiredList, 1);
        objectiveRow.Component = &objectiveComponent;
        first.Component = &firstComponent;
        second.Component = &secondComponent;
        retired.Component = &retiredComponent;
        var canvasList = stackalloc AtkResNode*[]
        {
            &footer, &summaryBox, (AtkResNode*)&first, (AtkResNode*)&second, &objectiveBox, (AtkResNode*)&objectiveRow,
            &descriptionBox, (AtkResNode*)&description, (AtkResNode*)&retired,
        };
        var journal = JournalComponent(&canvas, canvasList, 9);
        canvas.Component = &journal;
        var addonList = stackalloc AtkResNode*[] { (AtkResNode*)&title, (AtkResNode*)&canvas, (AtkResNode*)&completed };
        var addon = new AddonJournalDetail { IsVisible = true, Flags1A1 = 1, Scale = 1.5f };
        var collision = new AtkCollisionNode { NodeId = 47, ParentNode = &viewport, Height = 438 };
        var scroll = new AtkComponentScrollBar
        {
            ContentNode = (AtkResNode*)&canvas, ContentCollisionNode = &collision, IsVertical = true,
            ScrollMaxPosition = 817, ContentNodeOffScreenLength = 817, ScrollPosition = 817, PendingScrollPosition = 817,
        };
        addon.ScrollBarNode = &scroll;
        addon.UldManager.NodeList = addonList;
        addon.UldManager.NodeListCount = 3;
        var gameGui = new ScenarioGameGui();
        gameGui.RegisterAddon("JournalDetail", (nint)(&addon));
        PluginEntry.GameGuiInterface = gameGui;

        handler.RefreshJournalDetail(&addon, ClientLanguage.English, 0);
        Assert.Equal(1, this.reads);
        Assert.Equal(0, titleWrites);
        Assert.Equal(0, measurements);
        Assert.Equal(0, writes);
        Assert.Equal(0, scrollBindings);
        Assert.Equal(817, scroll.ScrollMaxPosition);
        Assert.Equal(progress.QuestName, title.NodeText.ToString());
        Assert.Equal(message, description.NodeText.ToString());
        Assert.Equal(todo.Text, objective.NodeText.ToString());
        Assert.Equal(seq[1].Text, summary1.NodeText.ToString());
        Assert.Equal(wrappedSummary, summary2.NodeText.ToString());
        if (pending)
        {
            Assert.Equal(1, this.requests);
            Assert.Null(this.bodyHover);
            Assert.True(cache.Publish(key, cache.Generation, partialPlate));
            for (var i = 1; i <= 200; i++)
            {
                handler.RefreshJournalDetail(&addon, ClientLanguage.English, i * 10);
            }

            Assert.Equal(2, this.reads);
            Assert.Equal(1, this.requests);
            Assert.Equal(0, titleWrites);
            Assert.True(cache.Publish(key, cache.Generation, plate));
        }
        else
        {
            Assert.Equal(0, this.requests);
            Assert.Equal(JournalTitle, this.titleHover);
            Assert.Equal(string.Join(Environment.NewLine + Environment.NewLine, Description, Objective, FirstSummary, SecondSummary), this.bodyHover);
            Assert.Equal(new Vector2(776, 393), this.bodyTop);
            Assert.Equal(new Vector2(1496, 1050), this.bodyBottom);
            config.JournalDetailTranslationDisplayMode = JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips;
        }

        handler.RefreshJournalDetail(&addon, ClientLanguage.English, 4000);
        Assert.Equal(JournalTitle, title.NodeText.ToString());
        Assert.Equal(Description, description.NodeText.ToString());
        Assert.Equal(Objective, objective.NodeText.ToString());
        Assert.Equal(FirstSummary, summary1.NodeText.ToString());
        Assert.Equal(SecondSummary, summary2.NodeText.ToString());
        Assert.Equal(message, completed.NodeText.ToString());
        Assert.Equal(5, titleWrites);
        Assert.Equal(4, measurements);
        Assert.Equal(438, viewport.Height);
        Assert.Equal(-817, canvas.Y);
        Assert.Equal(334, descriptionBox.Height);
        Assert.Equal(526, objectiveBox.Y);
        Assert.Equal(80, objectiveBox.Height);
        Assert.Equal(606, summaryBox.Y);
        Assert.Equal(534, second.Y);
        Assert.Equal(471, retired.Y);
        Assert.Equal("For all Lady Laniaitte's disdain...", oldSummary.NodeText.ToString());
        Assert.Equal(1389, footer.Y);
        Assert.Equal(1418, canvas.Height);
        Assert.Equal(980, scroll.ScrollMaxPosition);
        Assert.Equal(980, scroll.ContentNodeOffScreenLength);
        Assert.Equal(817, scroll.ScrollPosition);
        Assert.Equal(0, scroll.ContentNodeOffset);
        Assert.Equal(1, scrollBindings);
        if (pending)
        {
            Assert.Null(this.titleHover);
            Assert.Null(this.bodyHover);
        }
        else
        {
            Assert.Equal(progress.QuestName, this.titleHover);
            Assert.Contains("If Inspector Briardien", this.bodyHover);
            Assert.Contains(todo.Text, this.bodyHover);
            Assert.Contains("Inspector's Log", this.bodyHover);
            Assert.Contains("Your questioning of Guguremu", this.bodyHover);
            Assert.DoesNotContain(seq[0].Text, this.bodyHover);
        }

        var priorWrites = writes;
        var lookups = this.reads;
        var registrations = this.hoverCalls;
        var priorReads = componentReads;
        var priorSequences = sequenceReads;
        for (var i = 1; i <= 1000; i++)
        {
            handler.RefreshJournalDetail(&addon, ClientLanguage.English, 4000 + i);
        }

        Assert.Equal(5, titleWrites);
        Assert.Equal(4, measurements);
        Assert.Equal(priorWrites, writes);
        Assert.Equal(lookups, this.reads);
        Assert.Equal(registrations, this.hoverCalls);
        Assert.Equal(priorSequences, sequenceReads);
        Assert.InRange(componentReads - priorReads, 1, 40);
        Assert.Equal(1, scrollBindings);

        config.JournalDetailTranslationDisplayMode = pending
            ? JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips
            : JournalTranslationDisplayMode.NativeUiTranslation;
        handler.RefreshJournalDetail(&addon, ClientLanguage.English, 5000);
        Assert.Equal(5, titleWrites);
        Assert.Equal(4, measurements);
        Assert.Equal(priorWrites, writes);
        Assert.Equal(lookups, this.reads);
        Assert.Equal(pending ? progress.QuestName : null, this.titleHover);

        // Scrolling changes section visibility and may reset just one field.
        scroll.SetScrollPosition(pending ? 980 : 0);
        Assert.Equal(pending ? -980 : 0, canvas.Y);
        if (pending)
        {
            Assert.Equal(438, footer.Y + footer.Height + canvas.Y);
        }

        second.NodeFlags = 0;
        first.NodeFlags = NodeFlags.Visible;
        SetVisibleTitle(&objective, todo.Text);
        handler.RefreshJournalDetail(&addon, ClientLanguage.English, 5250);
        Assert.Equal(Objective, objective.NodeText.ToString());
        Assert.Equal(6, titleWrites);
        Assert.Equal(4, measurements);
        Assert.Equal(lookups, this.reads);
        if (pending)
        {
            config.TranslateJournalDetail = false;
        }
        else
        {
            config.JournalDetailTranslationDisplayMode = JournalTranslationDisplayMode.TooltipTranslation;
        }

        handler.RefreshJournalDetail(&addon, ClientLanguage.English, 5251);
        Assert.Equal(progress.QuestName, title.NodeText.ToString());
        Assert.Equal(message, description.NodeText.ToString());
        Assert.Equal(todo.Text, objective.NodeText.ToString());
        Assert.Equal(seq[1].Text, summary1.NodeText.ToString());
        Assert.Equal(wrappedSummary, summary2.NodeText.ToString());
        Assert.Equal(22, description.Height);
        Assert.Equal(TextFlags.WordWrap, description.TextFlags);
        Assert.Equal(257, descriptionBox.Height);
        Assert.Equal(449, objectiveBox.Y);
        Assert.Equal(59, objectiveBox.Height);
        Assert.Equal(508, summaryBox.Y);
        Assert.Equal(469, second.Y);
        Assert.Equal(1226, footer.Y);
        Assert.Equal(1255, canvas.Height);
        Assert.Equal(pending ? -817 : 0, canvas.Y);
        Assert.Equal(817, scroll.ScrollMaxPosition);
        Assert.Equal(pending ? 817 : 0, scroll.ScrollPosition);
        Assert.Equal(2, scrollBindings);
        Assert.Equal(11, titleWrites);
        if (!pending)
        {
            Assert.Equal(JournalTitle, this.titleHover);
            Assert.Contains(SecondSummary, this.bodyHover);
        }

        config.TranslateJournalDetail = true;
        config.JournalDetailTranslationDisplayMode = JournalTranslationDisplayMode.NativeUiTranslation;
        handler.RefreshJournalDetail(&addon, ClientLanguage.English, 5252);
        Assert.Equal(JournalTitle, title.NodeText.ToString());
        Assert.Null(this.bodyHover);
        Assert.Null(this.titleHover);
        if (pending)
        {
            SetVisibleTitle(&objective, "New objective from the game.");
        }

        handler.OnPluginUnload();
        Assert.Equal(progress.QuestName, title.NodeText.ToString());
        Assert.Equal(message, description.NodeText.ToString());
        Assert.Equal(pending ? "New objective from the game." : todo.Text, objective.NodeText.ToString());
        Assert.Equal(1255, canvas.Height);
        Assert.Equal(1226, footer.Y);
        Assert.Equal(817, scroll.ScrollMaxPosition);
        Assert.Equal(4, scrollBindings);
        var afterUnload = titleWrites;
        handler.OnPluginUnload();
        Assert.Equal(afterUnload, titleWrites);

        if (!pending)
        {
            // Newly accepted quests may have no history at all. The empty
            // placeholders must neither block the body nor receive the teaser.
            SetVisibleTitle(&summary1, string.Empty);
            SetVisibleTitle(&summary2, string.Empty);
            config.OverlayOnlyLanguage = true;
            handler.RefreshJournalDetail(&addon, ClientLanguage.English, 6000);
            Assert.Equal(afterUnload, titleWrites);
            Assert.Equal(Description + Environment.NewLine + Environment.NewLine + Objective, this.bodyHover);
            config.OverlayOnlyLanguage = false;
            handler.RefreshJournalDetail(&addon, ClientLanguage.English, 6001);
            Assert.Equal(Description, description.NodeText.ToString());
            Assert.Equal(Objective, objective.NodeText.ToString());
            Assert.Equal(string.Empty, summary1.NodeText.ToString());
            Assert.Equal(string.Empty, summary2.NodeText.ToString());
            Assert.Equal(message, completed.NodeText.ToString());

            // Selecting a completed quest hides the active panel first. It must
            // be restored before its text can be captured on a later selection.
            canvas.NodeFlags = 0;
            scroll.ContentNode = &completedBox;
            var previousBindings = scrollBindings;
            completedBox.NodeFlags = NodeFlags.Visible;
            SetVisibleTitle(&completed, seq[3].Text);
            plate.TranslatedQuestMessage = Description;
            Assert.True(cache.Publish(key, cache.Generation, plate));
            handler.RefreshJournalDetail(&addon, ClientLanguage.English, 6300);
            Assert.Equal(message, description.NodeText.ToString());
            Assert.Equal(todo.Text, objective.NodeText.ToString());
            Assert.Equal(1255, canvas.Height);
            Assert.Equal(Description, completed.NodeText.ToString());
            Assert.Equal(previousBindings, scrollBindings);
            Assert.True(scroll.ContentNode == &completedBox);
            Assert.Equal(JournalTitle, title.NodeText.ToString());
            handler.RefreshJournalDetail(&addon, ClientLanguage.English, 6600);
            config.TranslateJournalDetail = false;
            handler.RefreshJournalDetail(&addon, ClientLanguage.English, 6601);
            Assert.Equal(progress.QuestName, title.NodeText.ToString());
            Assert.Equal(seq[3].Text, completed.NodeText.ToString());

            config.TranslateJournalDetail = true;
            canvas.NodeFlags = NodeFlags.Visible;
            completedBox.NodeFlags = 0;
            handler.RefreshJournalDetail(&addon, ClientLanguage.English, 6700);
            Assert.Equal(JournalTitle, title.NodeText.ToString());
            SetVisibleTitle(&title, "A new quest in the same window");
            handler.OnPluginUnload();
            Assert.Equal("A new quest in the same window", title.NodeText.ToString());
            Assert.Equal(message, description.NodeText.ToString());
        }
    }

    /// <summary>Alternates a quest with history and one with two objectives without closing the window.</summary>
    private unsafe void ReplaySelections(QuestProgressSnapshot sapphire, QuestProgressSnapshot friendship)
    {
        var config = new Config { Lang = 28, TranslateJournalDetail = true };
        var target = RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(config.Lang);
        var scope = new TranslationReuseScope("en", target, config.ChosenTransEngine, config.TranslateAlreadyTranslatedTexts);
        var cache = new QuestPlateRuntimeCache();
        var handler = this.CreateJournalHandler(config, cache, scope);
        var version = PluginEntry.GetGameVersion()!;
        var first = QuestCanonicalData.Create(sapphire, version).ToQuestPlate("en", target, config.ChosenTransEngine, DateTime.UtcNow);
        var second = QuestCanonicalData.Create(friendship, version).ToQuestPlate("en", target, config.ChosenTransEngine, DateTime.UtcNow);
        var history = sapphire.QuestSeqTexts;
        var task = sapphire.QuestSteps[3];
        var julchiezain = friendship.QuestSteps[1];
        var lycelle = friendship.QuestSteps[2];
        const string lastParagraph = "Você decide consultar Gaius e planejar o próximo passo.";
        first.TranslatedQuestName = "Durma agora em Safira";
        first.SetTranslatedSummaryText(history[4].KeyText, history[4].Text, "Valdeaulin relata a missão.");
        first.SetTranslatedSummaryText(history[1].KeyText, history[1].Text, "As tropas de Porta Praetoria.");
        first.SetTranslatedSummaryText(history[2].KeyText, history[2].Text, "O Quartel-General da Aliança.");
        first.SetTranslatedSummaryText(history[3].KeyText, history[3].Text, lastParagraph);
        first.SetTranslatedObjectiveText(task.KeyText, task.Text, "Fale com Gaius novamente.");
        second.TranslatedQuestName = "Uma amizade elegante";
        second.SetTranslatedSummaryText(friendship.QuestSeqTexts[0].KeyText, friendship.QuestSeqTexts[0].Text, "Peyraquile parece animado.");
        second.SetTranslatedObjectiveText(julchiezain.KeyText, julchiezain.Text, "Fale com Julchiezain.");
        second.SetTranslatedObjectiveText(lycelle.KeyText, lycelle.Text, "Fale com Lycelle.");
        Assert.True(cache.Publish(QuestPlateRuntimeCache.CreateKey(first, scope), cache.Generation, first));
        Assert.True(cache.Publish(QuestPlateRuntimeCache.CreateKey(second, scope), cache.Generation, second));

        var viewport = new AtkResNode { NodeId = 40, Width = 480, Height = 438 };
        var canvas = new AtkComponentNode
        {
            NodeId = 43, Type = (NodeType)1010, NodeFlags = NodeFlags.Visible, ParentNode = &viewport, Width = 394,
        };
        var body = new AtkResNode { NodeId = 5, ParentNode = (AtkResNode*)&canvas, Width = 391 };
        var tasks = new AtkResNode { NodeId = 9, ParentNode = (AtkResNode*)&canvas };
        var summaries = new AtkResNode { NodeId = 49, ParentNode = (AtkResNode*)&canvas, Width = 390 };
        var footer = new AtkResNode { NodeId = 53, ParentNode = (AtkResNode*)&canvas, Height = 29 };
        var row = new AtkComponentNode { NodeId = 12, Type = (NodeType)1017, ParentNode = &tasks, Width = 388, Y = 38 };
        var clone = new AtkComponentNode { NodeId = 120601, Type = (NodeType)1017, ParentNode = &tasks, Width = 388 };
        row.NextSiblingNode = (AtkResNode*)&clone;
        var buffers = stackalloc byte[7 * 4096];
        var title = JournalText(38, null, buffers, string.Empty);
        var description = JournalText(8, &body, buffers + 4096, string.Empty);
        description.X = 19;
        description.Width = 372;
        var objective = JournalText(3, (AtkResNode*)&row, buffers + 8192, string.Empty);
        var other = JournalText(3, (AtkResNode*)&clone, buffers + 12288, lycelle.Text);
        objective.X = other.X = 20;
        objective.Y = other.Y = 2;
        var rowList = stackalloc AtkResNode*[] { (AtkResNode*)&objective };
        var cloneList = stackalloc AtkResNode*[] { (AtkResNode*)&other };
        var rowComponent = JournalComponent(&row, rowList, 1);
        var cloneComponent = JournalComponent(&clone, cloneList, 1);
        row.Component = &rowComponent;
        clone.Component = &cloneComponent;
        var summaryRows = stackalloc AtkComponentNode[3];
        var summaryTexts = stackalloc AtkTextNode[3];
        var summaryList = stackalloc AtkResNode*[3];
        var components = stackalloc AtkComponentBase[3];
        for (var j = 0; j < 3; j++)
        {
            summaryRows[j] = new AtkComponentNode
            {
                NodeId = j == 0 ? 52u : (uint)(520700 + j), Type = (NodeType)1009,
                ParentNode = &summaries, Width = 390, Height = 110, Y = 28 + (j * 130),
                NextSiblingNode = j == 2 ? null : (AtkResNode*)&summaryRows[j + 1],
            };
            summaryTexts[j] = JournalText(2, (AtkResNode*)&summaryRows[j], buffers + ((4 + j) * 4096), history[j + 1].Text);
            summaryList[j] = (AtkResNode*)&summaryTexts[j];
            components[j] = JournalComponent(&summaryRows[j], &summaryList[j], 1);
            summaryRows[j].Component = &components[j];
        }

        var canvasList = stackalloc AtkResNode*[]
        {
            &footer, (AtkResNode*)&summaryRows[0], (AtkResNode*)&summaryRows[1], (AtkResNode*)&summaryRows[2],
            (AtkResNode*)&row, (AtkResNode*)&clone, (AtkResNode*)&description,
        };
        var journal = JournalComponent(&canvas, canvasList, 7);
        canvas.Component = &journal;
        var addonList = stackalloc AtkResNode*[] { (AtkResNode*)&title, (AtkResNode*)&canvas };
        var addon = new AddonJournalDetail { IsVisible = true, Flags1A1 = 1, Scale = 1.5f };
        addon.UldManager.NodeList = addonList;
        addon.UldManager.NodeListCount = 2;
        var collision = new AtkCollisionNode { NodeId = 47, ParentNode = &viewport, Height = 438 };
        var scroll = new AtkComponentScrollBar { ContentNode = (AtkResNode*)&canvas, ContentCollisionNode = &collision, IsVertical = true };
        addon.ScrollBarNode = &scroll;
        var separator = Environment.NewLine + Environment.NewLine;
        const string softBreak = "\u0002\u0010\u0001\u0003";
        const string wrappedTask = "Speak " + softBreak + "with " + softBreak + "Julchiez" + softBreak + "ain.";
        Assert.Equal("Speak with Julchiezain.", julchiezain.Text);
        for (var i = 0; i < 6; i++)
        {
            var hasHistory = i % 2 == 0;
            var selected = hasHistory ? sapphire : friendship;
            var source = hasHistory ? history[4].Text : friendship.QuestSeqTexts[0].Text;
            var currentTask = hasHistory ? task.Text : wrappedTask;
            SetVisibleTitle(&title, selected.QuestName);
            SetVisibleTitle(&description, source);
            SetVisibleTitle(&objective, currentTask);
            if (!hasHistory)
            {
                // The probe ends with glyph-sized nodes left by a previous auto-adjust.
                objective.Width = 48;
                description.Width = 242;
                objective.TextFlags = description.TextFlags =
                    TextFlags.AutoAdjustNodeSize | TextFlags.WordWrap | TextFlags.MultiLine;
            }

            // The game retains text on hidden clones, including their nonzero local Y.
            body.Y = hasHistory ? 192 : 72;
            body.Height = (ushort)(hasHistory ? 377 : 77);
            tasks.Y = body.Y + body.Height;
            tasks.Height = (ushort)(hasHistory ? 115 : 122);
            clone.Y = hasHistory ? 73 : 101;
            if (hasHistory)
            {
                summaries.Y = 684;
                summaries.Height = 441;
                for (var j = 0; j < 3; j++)
                {
                    SetVisibleTitle(&summaryTexts[j], history[j + 1].Text);
                }
            }
            else
            {
                SetVisibleTitle(&other, lycelle.Text);
            }

            footer.Y = hasHistory ? 1125 : 271;
            canvas.Height = (ushort)(footer.Y + footer.Height);
            canvas.Y = 0;
            scroll.ScrollPosition = scroll.PendingScrollPosition = 0;
            scroll.ScrollMaxPosition = Math.Max(0, canvas.Height - viewport.Height);
            scroll.ContentNodeOffScreenLength = (short)scroll.ScrollMaxPosition;
            config.JournalDetailTranslationDisplayMode = i < 2
                ? JournalTranslationDisplayMode.TooltipTranslation
                : JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips;
            handler.RefreshJournalDetail(&addon, ClientLanguage.English, i * 500);
            Assert.Equal(0, this.requests);
            Assert.Equal(i + 1, this.reads);
            if (i < 2)
            {
                Assert.Equal(0, titleWrites);
                Assert.Equal(0, measurements);
                Assert.Equal(0, writes);
                Assert.Equal(hasHistory ? 368 : 48, objective.Width);
                Assert.Equal(currentTask, objective.NodeText.ToString());
                Assert.Equal(hasHistory
                    ? string.Join(separator, "Valdeaulin relata a missão.", "Fale com Gaius novamente.",
                        "As tropas de Porta Praetoria.", "O Quartel-General da Aliança.", lastParagraph)
                    : "Peyraquile parece animado." + separator + "Fale com Julchiezain." + Environment.NewLine + "Fale com Lycelle.", this.bodyHover);
                continue;
            }

            Assert.Equal(hasHistory ? "Durma agora em Safira" : "Uma amizade elegante", title.NodeText.ToString());
            Assert.Equal(hasHistory ? "Valdeaulin relata a missão." : "Peyraquile parece animado.", description.NodeText.ToString());
            Assert.Equal(hasHistory ? "Fale com Gaius novamente." : "Fale com Julchiezain.", objective.NodeText.ToString());
            Assert.Equal(0, (int)(objective.TextFlags & TextFlags.AutoAdjustNodeSize));
            Assert.Equal(368, objective.Width);
            Assert.Equal(372, description.Width);
            Assert.Equal(hasHistory ? lycelle.Text : "Fale com Lycelle.", other.NodeText.ToString());
            Assert.Equal(hasHistory ? lastParagraph : history[3].Text, summaryTexts[2].NodeText.ToString());
            Assert.Equal(hasHistory
                ? string.Join(separator, source, currentTask, history[1].Text, history[2].Text, history[3].Text)
                : source + separator + wrappedTask.Replace(softBreak, Environment.NewLine, StringComparison.Ordinal)
                    + Environment.NewLine + lycelle.Text, this.bodyHover);
            if (hasHistory)
            {
                scroll.SetScrollPosition(scroll.ScrollMaxPosition);
                var lastLine = canvas.Y + summaries.Y + summaryRows[2].Y + summaryTexts[2].Y + summaryTexts[2].Height;
                Assert.InRange(lastLine, 1, viewport.Height - footer.Height);
                Assert.Equal(438, canvas.Y + footer.Y + footer.Height);
            }

            handler.RefreshJournalDetail(&addon, ClientLanguage.English, (i * 500) + 250);
            Assert.Equal(i + 1, this.reads);
        }

        config.TranslateJournalDetail = false;
        handler.RefreshJournalDetail(&addon, ClientLanguage.English, 2800);
        Assert.Equal(wrappedTask, objective.NodeText.ToString());
        Assert.Equal(48, objective.Width);
        Assert.Equal(242, description.Width);
        Assert.Equal(TextFlags.AutoAdjustNodeSize | TextFlags.WordWrap | TextFlags.MultiLine, objective.TextFlags);
        Assert.Null(this.bodyHover);
    }

    /// <summary>Routes selections through the same cache and records native and hover work.</summary>
    private unsafe JournalDetailHandler CreateJournalHandler(
        Config config,
        QuestPlateRuntimeCache cache,
        TranslationReuseScope scope,
        QuestPlateRuntimeKey? expectedKey = null)
    {
        return new JournalDetailHandler(new QuestAddonHandlerDependencies
        {
            Config = config,
            TranslationService = null!,
            DisableTranslationAccordingToState = () => false,
            NormalizeText = text => text,
            FindQuestPlateCacheFirst = (lookup, source) =>
            {
                this.reads++;
                Assert.Equal("en", source.PersistenceCode);
                if (expectedKey.HasValue)
                {
                    Assert.Equal(expectedKey.Value, QuestPlateRuntimeCache.CreateKey(lookup, scope));
                }

                return cache.TryGet(lookup, scope, out var found) ? found : null;
            },
            FindQuestPlateByName = _ => throw new InvalidOperationException("Unexpected title lookup."),
            FindQuestPlate = _ => throw new InvalidOperationException("Unexpected lookup by wrapped message."),
            RequestAcceptedQuestPrefetch = (id, _) =>
            {
                if (expectedKey.HasValue)
                {
                    Assert.Equal(66974u, id);
                }

                this.requests++;
            },
            RegisterTranslatedHoverTooltipTextNode = (_, _, source, translated, ready, swap, _, _) =>
            {
                this.titleHover = ready ? swap == true ? source : translated : null;
                this.hoverCalls++;
            },
            RegisterTranslatedHoverTooltipBounds = (_, top, bottom, source, translated, ready, swap, _) =>
            {
                this.bodyHover = ready ? swap == true ? source : translated : null;
                this.bodyTop = top;
                this.bodyBottom = bottom;
                this.hoverCalls++;
            },
            RemoveHoverTooltipByPrefix = _ => this.bodyHover = this.titleHover = null,
            RegisterTranslatedHoverTooltipAddon = null!,
            RegisterTranslatedHoverTooltipResNode = null!,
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
    }

    /// <summary>Builds a real native text buffer with the original wrap flag.</summary>
    private static unsafe AtkTextNode JournalText(uint id, AtkResNode* parent, byte* buffer, string value)
    {
        var node = new AtkTextNode
        {
            NodeId = id, Type = NodeType.Text, NodeFlags = NodeFlags.Visible, ParentNode = parent,
            Width = 368, Height = 22, X = 21, Y = 6, FontSize = 14, TextFlags = TextFlags.WordWrap,
        };
        node.NodeText.StringPtr = buffer;
        node.NodeText.BufSize = 4096;
        SetVisibleTitle(&node, value);
        return node;
    }

    /// <summary>Uses the first ULD node as root, including the footer in the journal canvas.</summary>
    private static unsafe AtkComponentBase JournalComponent(AtkComponentNode* owner, AtkResNode** nodes, ushort count)
    {
        var component = new AtkComponentBase { OwnerNode = owner };
        component.UldManager.NodeList = nodes;
        component.UldManager.NodeListCount = count;
        component.UldManager.RootNode = nodes[0];
        return component;
    }

    /// <summary>Looks up a top-level addon node in the fixture.</summary>
    [UnmanagedCallersOnly]
    private static unsafe AtkResNode* JournalNode(AtkUnitBase* addon, uint id)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node->NodeId == id)
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>Supplies controlled native heights to exercise growth at both layout levels.</summary>
    [UnmanagedCallersOnly]
    private static unsafe void ResizeJournalText(AtkTextNode* node)
    {
        node->Height = (ushort)(node->NodeId switch
        {
            8 => 300,
            3 => 40,
            _ => node->ParentNode->NodeId == 52 ? 500 : 120,
        });
    }

    /// <summary>Returns the assigned text width.</summary>
    [UnmanagedCallersOnly]
    private static unsafe ushort JournalWidth(AtkResNode* node) => node->Width;

    /// <summary>Returns the assigned text height.</summary>
    [UnmanagedCallersOnly]
    private static unsafe ushort JournalHeight(AtkResNode* node) => node->Height;

    /// <summary>Records one native height change.</summary>
    [UnmanagedCallersOnly]
    private static unsafe void JournalSetHeight(AtkResNode* node, ushort height)
    {
        writes++;
        node->Height = height;
    }

    /// <summary>Records one native position change.</summary>
    [UnmanagedCallersOnly]
    private static unsafe void JournalSetY(AtkResNode* node, float y)
    {
        writes++;
        node->Y = y;
    }

    /// <summary>Models the native binding that records the current Y as the unscrolled origin.</summary>
    [UnmanagedCallersOnly]
    private static unsafe void JournalBindContent(
        AtkComponentScrollBar* scroll, AtkResNode* content, AtkCollisionNode* collision, ushort height)
    {
        scrollBindings++;
        scroll->ContentNode = content;
        scroll->ContentCollisionNode = collision;
        scroll->ContentNodeOffset = (short)content->Y;
        scroll->ScrollMaxPosition = Math.Max(0, content->Height - (height == 0 ? collision->Height : height));
        scroll->ContentNodeOffScreenLength = (short)scroll->ScrollMaxPosition;
    }

    /// <summary>Models the scroll thumb, pending position and scrolled content as one native operation.</summary>
    [UnmanagedCallersOnly]
    private static unsafe void JournalSetScrollPosition(AtkComponentScrollBar* scroll, int position, byte current, byte pending)
    {
        var clamped = Math.Clamp(position, 0, scroll->ScrollMaxPosition);
        if (current != 0)
        {
            scroll->ScrollPosition = clamped;
        }

        if (pending != 0)
        {
            scroll->PendingScrollPosition = clamped;
        }

        scroll->ContentNode->Y = scroll->ContentNodeOffset - scroll->PendingScrollPosition;
        writes++;
    }

    /// <summary>Returns the observed phase for the runtime quest identifier.</summary>
    [UnmanagedCallersOnly]
    private static byte JournalSequence(ushort id)
    {
        sequenceReads++;
        return (byte)(id switch { 1438 => 3, 3895 => 4, 3959 => 2, _ => 0 });
    }
}

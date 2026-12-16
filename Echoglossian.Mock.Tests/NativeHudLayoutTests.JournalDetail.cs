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

using Echoglossian.Mock.Hosting;
using Echoglossian.Mock.Scenarios;
using Echoglossian.NativeUI.AddonHandlers.Quest;
using Echoglossian.NativeUI.Helpers;

using FFXIVClientStructs.FFXIV.Client.Game;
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
        this.WithJournalStubs(progress, pending: false);
    }

    /// <summary>Delays cache publication and checks cleanup on disable, reuse and unload.</summary>
    [Fact]
    public async Task JournalDetail_DelayedRowsRestoreOnlyOwnedTextAndLayout()
    {
        using var fixture = PreviewOwnedHostedSessionFixture.Create();
        await using var session = await HostedPreviewPluginSessionFactory.StartAsync(fixture.Options);
        Assert.True(QuestProgressResolver.TryResolveQuestProgress(
            new QuestProgressCapture(66974, 3, ClientLanguage.English), CancellationToken.None, out var progress));
        this.WithJournalStubs(progress, pending: true);
    }

    /// <summary>Installs renderer calls for this synchronous replay in the serial Mock assembly.</summary>
    private unsafe void WithJournalStubs(QuestProgressSnapshot progress, bool pending)
    {
        var gameGui = PluginEntry.GameGuiInterface;
        var find = AtkUnitBase.Addresses.GetNodeById.Value;
        var set = AtkTextNode.Addresses.SetText.Value;
        var resize = AtkTextNode.Addresses.ResizeNodeForCurrentText.Value;
        var width = AtkResNode.Addresses.GetWidth.Value;
        var height = AtkResNode.Addresses.GetHeight.Value;
        var setHeight = AtkResNode.Addresses.SetHeight.Value;
        var setY = AtkResNode.Addresses.SetYFloat.Value;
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
            QuestManager.Addresses.GetQuestSequence.Value = (nint)(delegate* unmanaged<ushort, byte>)&JournalSequence;
            titleWrites = 0;
            sequenceReads = 0;
            this.ReplayJournal(progress, pending);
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
        plate.SetTranslatedSummaryText(seq[2].KeyText, seq[2].Text, SecondSummary);
        plate.SetTranslatedSummaryText(seq[3].KeyText, seq[3].Text, Description);
        plate.SetTranslatedObjectiveText(todo.KeyText, todo.Text, Objective);
        var key = QuestPlateRuntimeCache.CreateKey(plate, scope);
        if (!pending)
        {
            Assert.True(cache.Publish(key, cache.Generation, plate));
        }

        var handler = new JournalDetailHandler(new QuestAddonHandlerDependencies
        {
            Config = config,
            TranslationService = null!,
            DisableTranslationAccordingToState = () => false,
            NormalizeText = text => text,
            FindQuestPlateCacheFirst = (lookup, source) =>
            {
                this.reads++;
                Assert.Equal("en", source.PersistenceCode);
                Assert.Equal(key, QuestPlateRuntimeCache.CreateKey(lookup, scope));
                return cache.TryGet(lookup, scope, out var found) ? found : null;
            },
            FindQuestPlateByName = _ => throw new InvalidOperationException("Unexpected title lookup."),
            FindQuestPlate = _ => throw new InvalidOperationException("Unexpected lookup by wrapped message."),
            RequestAcceptedQuestPrefetch = (id, _) =>
            {
                Assert.Equal(66974u, id);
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
        first.NextSiblingNode = (AtkResNode*)&second;
        var buffers = stackalloc byte[6 * 4096];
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
        var objectiveList = stackalloc AtkResNode*[] { (AtkResNode*)&objective };
        var firstList = stackalloc AtkResNode*[] { (AtkResNode*)&summary1 };
        var secondList = stackalloc AtkResNode*[] { (AtkResNode*)&summary2 };
        var objectiveComponent = JournalComponent(&objectiveRow, objectiveList, 1);
        var firstComponent = JournalComponent(&first, firstList, 1);
        var secondComponent = JournalComponent(&second, secondList, 1);
        objectiveRow.Component = &objectiveComponent;
        first.Component = &firstComponent;
        second.Component = &secondComponent;
        var canvasList = stackalloc AtkResNode*[]
        {
            &footer, &summaryBox, (AtkResNode*)&first, (AtkResNode*)&second, &objectiveBox, (AtkResNode*)&objectiveRow,
            &descriptionBox, (AtkResNode*)&description,
        };
        var journal = JournalComponent(&canvas, canvasList, 8);
        canvas.Component = &journal;
        var addonList = stackalloc AtkResNode*[] { (AtkResNode*)&title, (AtkResNode*)&canvas, (AtkResNode*)&completed };
        var addon = new AtkUnitBase { IsVisible = true, Flags1A1 = 1, Scale = 1.5f };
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
        Assert.Equal(progress.QuestName, title.NodeText.ToString());
        Assert.Equal(message, description.NodeText.ToString());
        Assert.Equal(todo.Text, objective.NodeText.ToString());
        Assert.Equal(seq[1].Text, summary1.NodeText.ToString());
        Assert.Equal(wrappedSummary, summary2.NodeText.ToString());
        if (pending)
        {
            Assert.Equal(1, this.requests);
            Assert.Null(this.bodyHover);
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
        Assert.Equal(1389, footer.Y);
        Assert.Equal(1418, canvas.Height);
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
        canvas.Y = 0;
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
        Assert.Equal(0, canvas.Y);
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
            completedBox.NodeFlags = NodeFlags.Visible;
            SetVisibleTitle(&completed, seq[3].Text);
            plate.TranslatedQuestMessage = Description;
            Assert.True(cache.Publish(key, cache.Generation, plate));
            handler.RefreshJournalDetail(&addon, ClientLanguage.English, 6300);
            Assert.Equal(message, description.NodeText.ToString());
            Assert.Equal(todo.Text, objective.NodeText.ToString());
            Assert.Equal(1255, canvas.Height);
            Assert.Equal(Description, completed.NodeText.ToString());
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

    /// <summary>Returns the observed phase for the runtime quest identifier.</summary>
    [UnmanagedCallersOnly]
    private static byte JournalSequence(ushort id)
    {
        sequenceReads++;
        return (byte)(id == 1438 ? 3 : 0);
    }
}

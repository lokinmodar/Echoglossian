// <copyright file="MockRuntimeScenarioTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Autofac;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Gui;
using Dalamud.Game.Gui.NamePlate;
using Dalamud.Plugin.Services;
using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.Mock.Hosting;
using Echoglossian.Mock.Scenarios;
using Echoglossian.UIOverlays.TextPresentation;
using FluentAssertions;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Echoglossian.Mock.Tests;

/// <summary>
/// Covers test-scenario services that make DalaMock hosted sessions actionable.
/// </summary>
public sealed class MockRuntimeScenarioTests
{
    /// <summary>
    /// Verifies that hosted startup can use a lifecycle replacement that records
    /// plugin registrations and can dispatch callbacks in tests.
    /// </summary>
    /// <returns>A task that completes after the hosted session has been exercised.</returns>
    [Fact]
    public async Task StartAsync_can_drive_registered_addon_lifecycle_events()
    {
        using var fixture = PreviewOwnedHostedSessionFixture.Create(
            config: new global::Echoglossian.Config
            {
                Translate = true,
                TranslateJournalAccept = true,
            });

        await using var session = await HostedPreviewPluginSessionFactory.StartAsync(
            fixture.Options with
            {
                ServiceReplacements = new Dictionary<Type, Type>
                {
                    [typeof(IAddonLifecycle)] = typeof(ScenarioAddonLifecycle),
                },
            });

        var lifecycle = session.Container.GetContainer().Resolve<ScenarioAddonLifecycle>();
        lifecycle.RegisteredListeners.Should().Contain(listener =>
            listener.EventType == AddonEvent.PreSetup &&
            listener.AddonName == "JournalAccept");

        var received = false;
        lifecycle.RegisterListener(
            AddonEvent.PreDraw,
            "MockSurface",
            (evt, args) =>
            {
                evt.Should().Be(AddonEvent.PreDraw);
                args.Should().NotBeNull();
                received = true;
            });

        lifecycle.Raise(AddonEvent.PreDraw, "MockSurface");

        received.Should().BeTrue();
    }

    /// <summary>
    /// Verifies that hosted startup can use a nameplate replacement that records
    /// plugin subscriptions and can dispatch update callbacks in tests.
    /// </summary>
    /// <returns>A task that completes after nameplate callbacks have been exercised.</returns>
    [Fact]
    public async Task StartAsync_can_drive_nameplate_update_events()
    {
        using var fixture = PreviewOwnedHostedSessionFixture.Create(
            config: new global::Echoglossian.Config
            {
                Translate = true,
                TranslateNamePlates = true,
            });

        await using var session = await HostedPreviewPluginSessionFactory.StartAsync(
            fixture.Options with
            {
                ServiceReplacements = new Dictionary<Type, Type>
                {
                    [typeof(INamePlateGui)] = typeof(ScenarioNamePlateGui),
                },
            });

        var namePlateGui = session.Container.GetContainer().Resolve<ScenarioNamePlateGui>();
        namePlateGui.NamePlateUpdateSubscriberCount.Should().BeGreaterThan(0);

        var received = false;
        namePlateGui.OnNamePlateUpdate += (_, handlers) =>
        {
            handlers.Should().BeEmpty();
            received = true;
        };

        namePlateGui.RaiseNamePlateUpdate(
            context: null!,
            Array.Empty<INamePlateUpdateHandler>());

        received.Should().BeTrue();
    }

    /// <summary>
    /// Verifies that hosted startup can use a game GUI replacement that resolves
    /// addon pointers registered by a test scenario.
    /// </summary>
    /// <returns>A task that completes after the game GUI replacement has been exercised.</returns>
    [Fact]
    public async Task StartAsync_can_resolve_registered_game_gui_addons()
    {
        using var fixture = PreviewOwnedHostedSessionFixture.Create();

        await using var session = await HostedPreviewPluginSessionFactory.StartAsync(
            fixture.Options with
            {
                ServiceReplacements = new Dictionary<Type, Type>
                {
                    [typeof(IGameGui)] = typeof(ScenarioGameGui),
                },
            });

        var gameGui = session.Container.GetContainer().Resolve<ScenarioGameGui>();
        var addonAddress = new IntPtr(0x230);

        gameGui.RegisterAddon("JournalAccept", addonAddress, index: 1);

        gameGui.GetAddonByName("JournalAccept", 1).Should().Be(addonAddress);
        gameGui.GetAddonByName("JournalAccept", 2).Should().Be(IntPtr.Zero);
    }

    /// <summary>
    /// Verifies that a scenario can reproduce the raw and adjusted action ids
    /// that the live game reports for one ActionDetail hover.
    /// </summary>
    [Fact]
    public void ScenarioGameGui_can_publish_distinct_raw_and_resolved_action_ids()
    {
        var gameGui = new ScenarioGameGui();
        HoveredAction? received = null;
        gameGui.HoveredActionChanged += (_, action) => received = action;

        gameGui.SetHoveredAction(
            baseActionId: 20,
            resolvedActionId: 1695,
            detailKind: DetailKind.GeneralAction);

        gameGui.HoveredAction.BaseActionId.Should().Be(20);
        gameGui.HoveredAction.ActionId.Should().Be(1695);
        gameGui.HoveredAction.DetailKind.Should().Be(DetailKind.GeneralAction);
        received.Should().NotBeNull();
        received!.BaseActionId.Should().Be(20);
        received.ActionId.Should().Be(1695);
    }

    /// <summary>Checks real item links and both card fields across successive selections.</summary>
    /// <returns>The hosted scenario.</returns>
    [Fact]
    public async Task TripleTriadCard_ItemLinksResolveCurrentSheetText()
    {
        var config = new Config { Translate = false };
        using var fixture = PreviewOwnedHostedSessionFixture.Create(config: config);
        await using var session = await HostedPreviewPluginSessionFactory.StartAsync(fixture.Options);
        var manager = session.Container.GetContainer().Resolve<IDataManager>();
        var language = global::Echoglossian.Echoglossian.ClientStateInterface.ClientLanguage;
        var items = manager.GetExcelSheet<Item>(language);
        var cards = manager.GetExcelSheet<TripleTriadCard>(language);
        global::Echoglossian.Echoglossian.TryCollectTripleTriadCardIds(out var ids).Should().BeTrue();
        ids.Should().BeEquivalentTo(cards.Select(row => row.RowId).Where(id => id != 0));
        ids.Should().Contain(new uint[] { 1, 2, 74 }).And.NotContain(0u);
        foreach (var (itemId, cardId) in new[] { (9772u, 1u), (9773u, 2u), (9772u, 1u) })
        {
            var link = global::Echoglossian.Echoglossian.GetTripleTriadCardId(items.GetRow(itemId));
            link.Should().Be(cardId);
            global::Echoglossian.Echoglossian.TryBuildTripleTriadCardPayload(link, out var card).Should().BeTrue();
            card.ReferenceId.Should().Be(cardId);
            var expected = cards.GetRow(cardId);
            card.Name.Should().Be(expected.Name.ExtractText().Trim());
            card.Description.Should().NotBeNullOrWhiteSpace().And.Be(expected.Description.ExtractText().Trim());
        }

        var source = new SourceClientLanguage("en", "en");
        var plugin = session.Plugin;
        var cache = ReferenceTextCacheRegistry.TripleTriadCardTexts;
        global::Echoglossian.Echoglossian.TryBuildTripleTriadCardPayload(1, out var first).Should().BeTrue();
        global::Echoglossian.Echoglossian.TryBuildTripleTriadCardPayload(2, out var second).Should().BeTrue();
        plugin.ResolveTripleTriadCardText(1, source).Should().Be($"{first.Name}\n\n{first.Description}");
        var current = plugin.ResolveTripleTriadCardText(2, source);
        current.Should().Be($"{second.Name}\n\n{second.Description}");
        plugin.ResolveTripleTriadCardText(2, source).Should().BeSameAs(current);
        try
        {
            first.TranslatedName = "Dodô";
            first.TranslatedDescription = "Ave";
            cache.Update(ReferenceTextPersistenceHelper.CreateCanonicalRow<TripleTriadCardText>(
                source.PersistenceCode, RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(config.Lang),
                config.ChosenTransEngine, null, first, first));
            plugin.ResolveTripleTriadCardText(2, source).Should().Be(current);
            plugin.ResolveTripleTriadCardText(1, source).Should().Be("Dodô\n\nAve");
            plugin.ResolveTripleTriadCardText(0, source).Should().BeNull();
        }
        finally
        {
            cache.Clear();
        }

        global::Echoglossian.Echoglossian.GetTripleTriadCardId(items.GetRow(1)).Should().Be(0);
        global::Echoglossian.Echoglossian.TryBuildTripleTriadCardPayload(0, out _).Should().BeFalse();
    }

    /// <summary>
    ///     Verifies that the evaluator used by ActionDetail live-node matching
    ///     produces the same canonical text and fallback as the production
    ///     action capture path for game-provided ActionTransient data.
    /// </summary>
    /// <returns>A task that completes after the real game sheet is evaluated.</returns>
    [Fact]
    public async Task StartAsync_evaluates_action_transient_source_text_consistently()
    {
        using var fixture = PreviewOwnedHostedSessionFixture.Create();

        await using var session = await HostedPreviewPluginSessionFactory.StartAsync(fixture.Options);

        var container = session.Container.GetContainer();
        var dataManager = container.Resolve<IDataManager>();
        var actionTransientSheet = dataManager.GetExcelSheet<ActionTransient>(
            global::Echoglossian.Echoglossian.ClientStateInterface.ClientLanguage);
        actionTransientSheet.TryGetRow(15997, out var standardStep).Should().BeTrue();

        var actual = global::Echoglossian.Echoglossian.EvaluateStructuredTooltipSourceText(
            standardStep.Description.AsSpan());

        var expected = standardStep.Description.ExtractText();

        try
        {
            expected = global::Echoglossian.Echoglossian.SeStringEvaluator.Evaluate(
                    standardStep.Description,
                    language: global::Echoglossian.Echoglossian.ClientStateInterface.ClientLanguage)
                .ExtractText();
        }
        catch (InvalidOperationException)
        {
            // DalaMock cannot resolve dynamic game values outside a Framework instance.
        }

        actual.Should().NotBeNullOrWhiteSpace();
        actual.Should().Be(expected);
    }

    /// <summary>
    /// Verifies that DalaMock sheet data can supply a copied formatted SeString
    /// payload for swap presentation without a live game text-node pointer.
    /// </summary>
    /// <returns>A task that completes after the formatted sheet source is loaded.</returns>
    [Fact]
    public async Task StartAsync_copies_formatted_action_transient_payload_for_swap_presentation()
    {
        using var fixture = PreviewOwnedHostedSessionFixture.Create();

        await using var session = await HostedPreviewPluginSessionFactory.StartAsync(fixture.Options);

        var container = session.Container.GetContainer();
        var dataManager = container.Resolve<IDataManager>();
        var actionTransientSheet = dataManager.GetExcelSheet<ActionTransient>(
            global::Echoglossian.Echoglossian.ClientStateInterface.ClientLanguage);
        ActionTransient? formattedRow = null;

        foreach (var row in actionTransientSheet)
        {
            if (string.IsNullOrWhiteSpace(row.Description.ExtractText()) ||
                !HasSeStringPayload(row.Description))
            {
                continue;
            }

            formattedRow = row;
            break;
        }

        formattedRow.Should().NotBeNull("the game sheet should contain formatted action descriptions");
        var sourceRow = formattedRow.GetValueOrDefault();
        var sourcePayload = CopyPayload(sourceRow.Description);
        var presentation = new RichOriginalTextPresentation(
            sourceRow.Description.ExtractText(),
            sourcePayload);

        presentation.TryGetSeStringPayload(out var copiedPayload).Should().BeTrue();
        copiedPayload.ToArray().Should().Equal(sourcePayload);
        RichOriginalTextPresentationPolicy.CanUseFormattedSeString(
                TextPresentationBackendKind.PlainImGui,
                showsOriginalSwapText: true,
                presentation)
            .Should()
            .BeTrue();
        RichOriginalTextPresentationPolicy.CanUseFormattedSeString(
                TextPresentationBackendKind.RtlTexture,
                showsOriginalSwapText: true,
                presentation)
            .Should()
            .BeFalse();
    }

    /// <summary>
    /// Gets whether the source contains at least one non-text SeString payload.
    /// </summary>
    /// <param name="source">The game sheet source value.</param>
    /// <returns><see langword="true" /> when the source includes payload markers.</returns>
    private static bool HasSeStringPayload(ReadOnlySeString source)
    {
        return ((ReadOnlySpan<byte>)source).Contains((byte)0x02);
    }

    /// <summary>
    /// Copies the raw source bytes into managed storage for verification.
    /// </summary>
    /// <param name="source">The game sheet source value.</param>
    /// <returns>A managed copy of the source payload bytes.</returns>
    private static byte[] CopyPayload(ReadOnlySeString source)
    {
        return ((ReadOnlySpan<byte>)source).ToArray();
    }
}

// <copyright file="NativeHudLayoutTests.Replay.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.AddonHandlers.Quest;
using Echoglossian.NativeUI.Helpers;

using FFXIVClientStructs.FFXIV.Component.GUI;

using Xunit;

namespace Echoglossian.Mock.Tests;

/// <summary>Drives replay text through the GameWindow capture and presentation paths.</summary>
public sealed unsafe partial class NativeHudLayoutTests
{
    /// <summary>Checks the three display modes against both probed node sets.</summary>
    [Theory]
    [InlineData(true, JournalTranslationDisplayMode.NativeUiTranslation)]
    [InlineData(true, JournalTranslationDisplayMode.TooltipTranslation)]
    [InlineData(true, JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips)]
    [InlineData(false, JournalTranslationDisplayMode.NativeUiTranslation)]
    [InlineData(false, JournalTranslationDisplayMode.TooltipTranslation)]
    [InlineData(false, JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips)]
    public void Replay_UsesCurrentSelectionAndRestoresOnlyOwnedText(bool list, JournalTranslationDisplayMode mode)
    {
        this.WithJournalStubs(() =>
        {
            var config = new Config();
            var hover = new HoverTooltipManager(config, null!, null!, null!);
            var handler = new ReplayWindowHandler(
                list ? ReplayWindowHandler.ListAddon : ReplayWindowHandler.DetailAddon,
                config, hover, null!, null!);
            var root = new AtkResNode { NodeFlags = NodeFlags.Visible };
            var addon = new AtkUnitBase { IsVisible = true, Flags1A1 = 1, RootNode = &root };
            byte* buffer = stackalloc byte[4096 * 3];
            var title = JournalText(list ? 3u : 10u, &root, buffer, "Just Deserts");
            const string rawSummary = "The\u0002\u0010\u0001\u0003summary";
            var other = JournalText(list ? 3u : 35u, &root, buffer + 4096, list ? "Sidequests" : rawSummary);
            var level = JournalText(list ? 7u : 8u, &root, buffer + 8192, "Lv. 9");
            var nodes = stackalloc AtkResNode*[3] { (AtkResNode*)&title, (AtkResNode*)&other, (AtkResNode*)&level };
            addon.UldManager.NodeList = nodes;
            addon.UldManager.NodeListCount = 3;
            var source = CaptureReplay(handler, &addon);
            var titleKey = list ? "3:0" : "10:0";
            var otherKey = list ? "3:1" : "35:0";
            Assert.Equal(2, source.TextNodes.Count);
            Assert.Equal("Just Deserts", source.TextNodes[titleKey]);
            Assert.Equal(list ? "Sidequests" : rawSummary, source.TextNodes[otherKey]);

            var translation = DbFirstGameWindowPayload.Empty;
            translation.TextNodes[titleKey] = "Justa recompensa";
            translation.TextNodes[otherKey] = list ? "Secundárias" : "Resumo";
            var overlay = mode == JournalTranslationDisplayMode.TooltipTranslation;
            for (var i = 0; i < 3; i++)
            {
                ApplyReplay(handler, &addon, new SourceClientLanguage("en", "en"), source, translation, "entry", mode);
            }

            Assert.Equal(overlay ? 0 : 2, titleWrites);
            Assert.Equal(overlay ? "Just Deserts" : "Justa recompensa", title.NodeText.ToString());
            Assert.Equal(overlay ? source.TextNodes[otherKey] : translation.TextNodes[otherKey], other.NodeText.ToString());
            Assert.Equal("Lv. 9", level.NodeText.ToString());
            if (mode == JournalTranslationDisplayMode.NativeUiTranslation)
            {
                Assert.Empty(ReplayEntries(hover));
            }
            else
            {
                Assert.Equal(2, ReplayEntries(hover).Count);
                Assert.Contains(ReplayEntries(hover).Values, e => e.Body == (overlay ? "Justa recompensa" : "Just Deserts"));
                var expectedBody = overlay ? translation.TextNodes[otherKey] : list ? "Sidequests" : "The\nsummary";
                Assert.Contains(ReplayEntries(hover).Values, e => e.Body == expectedBody);
            }

            SetVisibleTitle(&title, "Rock the Castrum");
            if (!overlay)
            {
                RestoreReplay(handler, &addon, translation, source);
            }

            var next = CaptureReplay(handler, &addon);
            Assert.Equal("Rock the Castrum", next.TextNodes[titleKey]);
            Assert.Equal(source.TextNodes[otherKey], next.TextNodes[otherKey]);
            Assert.False(next.MatchesOriginal(source));
            root.NodeFlags = 0;
            Assert.True(CaptureReplay(handler, &addon).IsEmpty);
        });
    }

    /// <summary>Exercises the production capture path without resolving the live AtkStage singleton.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CaptureLivePayload")]
    private static extern DbFirstGameWindowPayload CaptureReplay(DbFirstGameWindowAddonHandler handler, AtkUnitBase* addon);

    /// <summary>Exercises the shared mode dispatcher with a resolved replay payload.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ApplyPayload")]
    private static extern void ApplyReplay(
        DbFirstGameWindowAddonHandler handler, AtkUnitBase* addon, SourceClientLanguage language,
        DbFirstGameWindowPayload source, DbFirstGameWindowPayload translation, string key, JournalTranslationDisplayMode mode);

    /// <summary>Exercises ownership checks on a recycled native control.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RestorePayloadIfNeeded")]
    private static extern void RestoreReplay(
        DbFirstGameWindowAddonHandler handler, AtkUnitBase* addon,
        DbFirstGameWindowPayload translation, DbFirstGameWindowPayload source);

    /// <summary>Reads registered hover text without starting ImGui.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "entries")]
    private static extern ref ConcurrentDictionary<string, HoverTooltipEntry> ReplayEntries(HoverTooltipManager hover);
}

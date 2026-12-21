// <copyright file="QuestTooltipTextHelperTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;

using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.LanguagesHandling;
using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.Helpers;
using Echoglossian.Persistence;

using Lumina.Text.ReadOnly;

using Xunit;

using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Tests;

/// <summary>
///     Covers canonical QuestPlate routing for native map-marker Tooltips.
/// </summary>
public sealed class QuestTooltipTextHelperTests
{
    private static readonly byte[] RawLineBreakPayload =
        [0x02, 0x10, 0x01, 0x03];

    /// <summary>
    ///     Ensures a level-prefixed Tooltip is resolved by its canonical quest
    ///     suffix and preserves the game-owned prefix.
    /// </summary>
    [Fact]
    public void TryResolveMarker_UsesCanonicalQuestSuffixAndPreservesLevelPrefix()
    {
        var resolved = QuestTooltipTextHelper.TryResolveMarker(
            "Lv. 15 Keyward Bound",
            static candidate => string.Equals(
                candidate,
                "Keyward Bound",
                StringComparison.Ordinal)
                ? "71002"
                : null,
            out var marker);

        Assert.True(resolved);
        Assert.Equal("Lv. 15", marker.LevelPrefix);
        Assert.Equal("Keyward Bound", marker.QuestName);
        Assert.Equal("71002", marker.QuestId);
        Assert.Equal(
            "Lv. 15 Ligado por Chaves",
            QuestTooltipTextHelper.BuildTranslatedText(
                marker,
                "Ligado por Chaves"));
    }

    /// <summary>
    ///     Ensures ordinary Tooltip text cannot be classified as a quest marker
    ///     without a short numeric level prefix and a sheet-confirmed suffix.
    /// </summary>
    [Theory]
    [InlineData("Keyward Bound")]
    [InlineData("Wonder Square West")]
    [InlineData("Item Level 15 Keyward Bound")]
    public void TryResolveMarker_RejectsNonMarkerTooltipText(string sourceText)
    {
        Assert.False(QuestTooltipTextHelper.TryResolveMarker(
            sourceText,
            static candidate => string.Equals(
                candidate,
                "Keyward Bound",
                StringComparison.Ordinal)
                ? "71002"
                : null,
            out _));
    }

    /// <summary>
    ///     Ensures a committed QuestPlate result wins before generic TooltipText
    ///     lookup and is projected onto the original node key.
    /// </summary>
    [Fact]
    public void TooltipHandler_QuestMarkerUsesCanonicalQuestResolutionBeforeGenericStore()
    {
        var genericLookupCalled = false;
        var handler = CreateHandler(
            static (_, _, _) => QuestTooltipTextResolution.Resolved(
                "Lv. 15 Ligado por Chaves"),
            _ =>
            {
                genericLookupCalled = true;
                return null;
            });
        var originalPayload = CreatePayload("Lv. 15 Keyward Bound");

        var resolved = InvokeSupplementalResolution(
            handler,
            originalPayload,
            out var translatedPayload);

        Assert.True(resolved);
        Assert.False(genericLookupCalled);
        Assert.Equal(
            "Lv. 15 Ligado por Chaves",
            Assert.Single(translatedPayload.TextNodes).Value);
        Assert.False(InvokeShouldPersist(
            handler,
            originalPayload,
            translatedPayload));
    }

    /// <summary>
    ///     Ensures a recognized marker awaiting its asynchronous QuestPlate read
    ///     cannot fall through to the generic translation provider.
    /// </summary>
    [Fact]
    public void TooltipHandler_PendingQuestMarkerSuppressesGenericLookupAndTranslationQueue()
    {
        var handler = CreateHandler(
            static (_, _, _) => QuestTooltipTextResolution.Pending,
            static _ => throw new InvalidOperationException(
                "Quest markers must not use generic TooltipText lookup."));
        var originalPayload = CreatePayload("Lv. 15 Keyward Bound");

        Assert.False(InvokeSupplementalResolution(
            handler,
            originalPayload,
            out _));
        Assert.False(InvokeShouldQueue(handler, originalPayload));
    }

    /// <summary>Checks that a completed canonical miss can use the normal Tooltip translation path.</summary>
    [Fact]
    public void TooltipHandler_MissingQuestTitleCanUseGenericLookupAndQueue()
    {
        var genericLookups = 0;
        var handler = CreateHandler(
            static (_, _, _) => QuestTooltipTextResolution.Missing,
            _ =>
            {
                genericLookups++;
                return null;
            });
        var originalPayload = CreatePayload("Lv. 15 Keyward Bound");

        WithGameData(() =>
        {
            Assert.False(InvokeSupplementalResolution(handler, originalPayload, out _));
            Assert.Equal(1, genericLookups);
            Assert.True(InvokeShouldQueue(handler, originalPayload));
        });
    }

    /// <summary>Checks that two timer ticks use the same stored translation with different live values.</summary>
    [Fact]
    public void TooltipHandler_ReusesFateTranslationWhileTheTimerAdvances()
    {
        var hashes = new List<string?>();
        var handler = CreateHandler(
            static (_, _, _) => QuestTooltipTextResolution.NotQuestMarker,
            lookup =>
            {
                hashes.Add(lookup.SourceContentHash);
                return new TooltipText
                {
                    TranslatedTextsAsText = """["Coisas Revenantes\nTempo restante: 0:00\nProgresso: 0%"]""",
                };
            });
        WithGameData(() =>
        {
            var first = CreatePayload("Revenant Things\nTime Remaining: 9:54\nProgress: 0%");
            var second = CreatePayload("Revenant Things\nTime Remaining: 9:53\nProgress: 33%");

            Assert.True(InvokeSupplementalResolution(handler, first, out var firstTranslation));
            Assert.True(InvokeSupplementalResolution(handler, second, out var secondTranslation));
            Assert.Equal(2, hashes.Count);
            Assert.Equal(hashes[0], hashes[1]);
            Assert.EndsWith("Tempo restante: 9:54\nProgresso: 0%", firstTranslation.TextNodes["2:0"]);
            Assert.EndsWith("Tempo restante: 9:53\nProgresso: 33%", secondTranslation.TextNodes["2:0"]);
        });
    }

    /// <summary>Runs a tooltip lookup with the Dalamud and language services installed.</summary>
    /// <param name="action">The lookup to execute.</param>
    private static void WithGameData(Action action)
    {
        var previousLanguages = PluginEntry.LangDict;
        var previousDataManager = PluginEntry.DManager;
        try
        {
            PluginEntry.LangDict = new Dictionary<int, LanguageInfo>();
            PluginEntry.DManager = DispatchProxy.Create<IDataManager, DataManagerProxy>();
            action();
        }
        finally
        {
            PluginEntry.LangDict = previousLanguages;
            PluginEntry.DManager = previousDataManager;
        }
    }

    /// <summary>Supplies a game data container to the tooltip lookup without requiring a game installation.</summary>
    private class DataManagerProxy : DispatchProxy
    {
        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            return targetMethod?.Name == "get_GameData"
                ? RuntimeHelpers.GetUninitializedObject(typeof(Lumina.GameData))
                : throw new NotSupportedException(targetMethod?.Name);
        }
    }

    /// <summary>
    ///     Ensures Tooltip projection removes only the transient native wrap
    ///     payload while preserving surrounding rich formatting.
    /// </summary>
    [Fact]
    public void ProjectTooltipReadablePayloadBytes_RemovesTransientWrapAndPreservesRichPayload()
    {
        const string originalText = "Lv. 15 Keyward Bound";
        const string translatedText = "Lv. 15 Ligado por Chaves";
        var richPayload = new SeStringBuilder()
            .AddUiForeground(500)
            .AddText(originalText)
            .AddUiForegroundOff()
            .Build()
            .Encode();
        var payloadWithWraps = ReplaceTextBytes(
            richPayload,
            originalText,
            [
                .. Encoding.UTF8.GetBytes("Lv. 15 Key"),
                .. RawLineBreakPayload,
                .. Encoding.UTF8.GetBytes("ward Bound"),
            ]);

        var projected = ReadableSeStringPayloadHelper
            .ProjectTooltipReadablePayloadBytes(
                payloadWithWraps,
                originalText,
                translatedText);

        Assert.Equal(
            payloadWithWraps,
            ReadableSeStringPayloadHelper
                .ResolvePreferredMatchingTooltipPayload(
                    payloadWithWraps,
                    currentPayload: null,
                    originalText));
        Assert.NotNull(projected);
        Assert.Equal(
            translatedText,
            new ReadOnlySeString(projected).ExtractText());
        Assert.Equal(-1, projected.AsSpan().IndexOf(RawLineBreakPayload));
        Assert.NotEqual(
            ReadOnlySeString.FromText(translatedText).Data.ToArray(),
            projected);
    }

    /// <summary>Creates one Tooltip handler with isolated resolver seams.</summary>
    private static TooltipHandler CreateHandler(
        Func<string, SourceClientLanguage, Action?, QuestTooltipTextResolution>
            questResolver,
        Func<TooltipText, TooltipText?> tooltipLookup)
    {
        return new TooltipHandler(
            new Config(),
            null!,
            null!,
            null!,
            null!,
            questResolver,
            tooltipLookup,
            static _ => [],
            static (_, _) => throw new InvalidOperationException(
                "These resolution tests must not persist TooltipText rows."));
    }

    /// <summary>Creates one single-node Tooltip payload.</summary>
    private static DbFirstGameWindowPayload CreatePayload(string text)
    {
        return new DbFirstGameWindowPayload(
            [],
            [],
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["2:0"] = text,
            });
    }

    /// <summary>Invokes the handler's supplemental resolution seam.</summary>
    private static bool InvokeSupplementalResolution(
        TooltipHandler handler,
        DbFirstGameWindowPayload originalPayload,
        out DbFirstGameWindowPayload translatedPayload)
    {
        var method = typeof(TooltipHandler).GetMethod(
                         "TryResolveSupplementalTranslatedPayload",
                         BindingFlags.Instance | BindingFlags.NonPublic,
                         binder: null,
                         types:
                         [
                             typeof(SourceClientLanguage),
                             typeof(DbFirstGameWindowPayload),
                             typeof(DbFirstGameWindowPayload).MakeByRefType(),
                         ],
                         modifiers: null) ??
                     throw new MissingMethodException(
                         typeof(TooltipHandler).FullName,
                         "TryResolveSupplementalTranslatedPayload");
        object?[] arguments =
        [
            new SourceClientLanguage("en", "en"),
            originalPayload,
            null,
        ];
        var resolved = Assert.IsType<bool>(method.Invoke(handler, arguments));
        translatedPayload = Assert.IsType<DbFirstGameWindowPayload>(
            arguments[2]);
        return resolved;
    }

    /// <summary>Invokes the operation-scoped translation queue policy.</summary>
    private static bool InvokeShouldQueue(
        TooltipHandler handler,
        DbFirstGameWindowPayload originalPayload)
    {
        var method = typeof(TooltipHandler).GetMethod(
                         "ShouldQueueNewGameWindowTranslation",
                         BindingFlags.Instance | BindingFlags.NonPublic,
                         binder: null,
                         types:
                         [
                             typeof(TranslationReuseScope),
                             typeof(DbFirstSourceOperation),
                             typeof(SourceClientLanguage),
                             typeof(DbFirstGameWindowPayload),
                             typeof(bool),
                         ],
                         modifiers: null) ??
                     throw new MissingMethodException(
                         typeof(TooltipHandler).FullName,
                         "ShouldQueueNewGameWindowTranslation");
        var scope = new TranslationReuseScope("en", "pt-BR", 0, false);
        return Assert.IsType<bool>(method.Invoke(
            handler,
            [
                scope,
                new DbFirstSourceOperation("en", 1) { Scope = scope },
                new SourceClientLanguage("en", "en"),
                originalPayload,
                false,
            ]));
    }

    /// <summary>Invokes the source-scoped supplemental persistence policy.</summary>
    private static bool InvokeShouldPersist(
        TooltipHandler handler,
        DbFirstGameWindowPayload originalPayload,
        DbFirstGameWindowPayload translatedPayload)
    {
        var method = typeof(TooltipHandler).GetMethod(
                         "ShouldPersistNewGameWindowPayload",
                         BindingFlags.Instance | BindingFlags.NonPublic,
                         binder: null,
                         types:
                         [
                             typeof(SourceClientLanguage),
                             typeof(DbFirstGameWindowPayload),
                             typeof(DbFirstGameWindowPayload),
                         ],
                         modifiers: null) ??
                     throw new MissingMethodException(
                         typeof(TooltipHandler).FullName,
                         "ShouldPersistNewGameWindowPayload");
        return Assert.IsType<bool>(method.Invoke(
            handler,
            [
                new SourceClientLanguage("en", "en"),
                originalPayload,
                translatedPayload,
            ]));
    }

    /// <summary>Replaces one plain text segment inside an encoded rich payload.</summary>
    private static byte[] ReplaceTextBytes(
        byte[] payload,
        string originalText,
        byte[] replacement)
    {
        var originalBytes = Encoding.UTF8.GetBytes(originalText);
        var textOffset = payload.AsSpan().IndexOf(originalBytes);
        Assert.True(textOffset >= 0);
        return
        [
            .. payload.AsSpan(0, textOffset).ToArray(),
            .. replacement,
            .. payload.AsSpan(textOffset + originalBytes.Length).ToArray(),
        ];
    }
}

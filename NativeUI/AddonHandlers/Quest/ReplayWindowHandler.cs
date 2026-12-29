// <copyright file="ReplayWindowHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.AddonHandlers.Toasts;

namespace Echoglossian.NativeUI.AddonHandlers.Quest;

/// <summary>Translates the visible replay rows and selected entry independently.</summary>
internal sealed class ReplayWindowHandler : DbFirstGameWindowAddonHandler
{
    internal const string ListAddon = "CutSceneReplay";
    internal const string DetailAddon = "AddonCutSceneReplayDetail";

    private readonly Func<QuestPlate, TranslationReuseScope, bool, Task<QuestPlate?>> findQuest;
    private long nextCheck;

    /// <summary>Initializes a handler for one replay window and its own display mode.</summary>
    internal ReplayWindowHandler(
        string addonName,
        Config config,
        HoverTooltipManager hover,
        TranslationService service,
        Func<QuestPlate, TranslationReuseScope, bool, Task<QuestPlate?>> findQuest)
        : base(
            addonName,
            config,
            hover,
            service,
            addonName == ListAddon ? static c => c.TranslateReplayList : static c => c.TranslateReplayDetail,
            useAtkValues: false,
            useTextNodes: true,
            displayModeSelector: addonName == ListAddon
                ? static c => c.ReplayListTranslationDisplayMode
                : static c => c.ReplayDetailTranslationDisplayMode)
    {
        this.findQuest = findQuest;
    }

    /// <inheritdoc />
    private protected override bool TryProjectUpdatedLivePayload(
        DbFirstGameWindowPayload livePayload,
        DbFirstGameWindowRuntimeState previous,
        out DbFirstGameWindowPayload original,
        out DbFirstGameWindowPayload translated)
    {
        original = previous.OriginalPayload;
        translated = previous.TranslatedPayload;
        return livePayload.MatchesOriginal(original) || livePayload.MatchesTranslated(translated);
    }

    /// <inheritdoc />
    protected override void OnLifecycleEvent(AddonEvent evt, AddonArgs args)
    {
        // Setup and refresh run before the game assigns the new row contents.
        this.RequestPreDrawRefresh();
    }

    /// <inheritdoc />
    protected override void OnPreDrawEvent(AddonEvent evt, AddonArgs args)
    {
        // Scrolling can recycle a renderer without a refresh event.
        var now = Environment.TickCount64;
        if (now >= this.nextCheck)
        {
            this.nextCheck = now + 200;
            this.RequestPreDrawRefresh();
        }

        base.OnPreDrawEvent(evt, args);
    }

    /// <inheritdoc />
    protected override bool ShouldReuseCompatiblePayloads() => false;

    /// <inheritdoc />
    protected override bool ShouldRestoreStaleTranslatedTextNodesOnPayloadChange() => true;

    /// <inheritdoc />
    protected override unsafe List<nint> ResolveTextNodeAddresses(AtkUnitBase* addon)
        => ResolveReplayNodes(addon, this.AddonName == ListAddon);

    /// <summary>Reads rendered categories from the list without touching the shared category bank.</summary>
    internal static unsafe List<nint> ResolveReplayNodes(AtkUnitBase* addon, bool list)
    {
        if (addon == null || !addon->IsReady || !addon->IsVisible ||
            addon->RootNode == null || !addon->RootNode->IsVisible())
        {
            return [];
        }

        var nodes = AddonTextNodeResolvers.ResolveReadableTextNodes(addon);
        nodes.RemoveAll(address =>
        {
            var node = (AtkTextNode*)address;
            var id = node->AtkResNode.NodeId;
            return list
                ? id != 3 && node->TextId is not (4805 or 4806)
                : id is 8 or 42 || (id is not (2 or 10 or 35 or 41) && node->TextId == 0);
        });
        return nodes;
    }

    /// <inheritdoc />
    protected override unsafe bool ShouldCaptureTextNode(AtkTextNode* textNode, string visibleText)
        => IsReplayText(visibleText);

    /// <summary>Rejects placeholders and unsupported macros instead of sending control bytes to a provider.</summary>
    internal static bool IsReplayText(string text)
    {
        var readable = text.Replace("\u0002\u0010\u0001\u0003", "\n", StringComparison.Ordinal);
        return readable.Any(char.IsLetter) && !readable.Contains('|') &&
            !readable.Contains('\u0002') && !readable.Contains('\u0003');
    }

    /// <summary>Normalizes the SeString newline macro for lookup while retaining the original for restoration.</summary>
    internal static string Readable(string text) =>
        text.Contains('\u0002') && ReadableSeStringPayloadHelper.TryExtractReadablePayloadText(
            Encoding.UTF8.GetBytes(text), out var readable) ? readable.ReplaceLineEndings("\n") : text;

    /// <inheritdoc />
    private protected override string GetHoverBody(string text) => Readable(text);

    /// <inheritdoc />
    private protected override async Task<bool> TranslateAndPersistGameWindowPayloadAsync(
        TranslationReuseScope scope,
        DbFirstSourceOperation sourceOperation,
        SourceClientLanguage sourceLanguage,
        DbFirstGameWindowPayload originalPayload)
    {
        if (scope.TranslationEngine is not { } engine)
        {
            return false;
        }

        var resolution = this.HandlerTranslationService.CaptureTranslatorResolution(engine, TranslationSurfaceGroup.Default);
        var version = GetGameVersion();
        var translated = await Task.Run(async () =>
        {
            var pending = originalPayload.TextNodes.ToDictionary(pair => pair.Key, pair => Readable(pair.Value));
            var result = DbFirstGameWindowPayload.Empty;
            foreach (var (key, title) in originalPayload.TextNodes)
            {
                if (!this.IsCurrentOperation(sourceOperation))
                {
                    return (DbFirstGameWindowPayload?)null;
                }

                var isTitle = this.AddonName == ListAddon
                    ? key.StartsWith("3:", StringComparison.Ordinal)
                    : key == "10:0";
                if (!isTitle || !QuestLuminaResolver.TryResolveQuestId(Readable(title), out var questId))
                {
                    continue;
                }

                var probe = new QuestPlate(
                    Readable(title), string.Empty, scope.SourceLanguageCode, null, null, questId,
                    scope.TargetLanguageCode, engine, null, null, version);
                var row = await this.findQuest(probe, scope, true).ConfigureAwait(false);
                ReuseQuest(row, key, pending, result.TextNodes);
            }

            if (pending.Count > 0)
            {
                this.ReuseReplayLabels(scope, version, pending, result.TextNodes);
            }

            if (pending.Count > 0)
            {
                if (!this.IsCurrentOperation(sourceOperation))
                {
                    return null;
                }

                var missing = await GenericAddonHandlerHelper.TranslatePayloadAsync(
                    originalPayload.AtkValues, originalPayload.StringArrayValues, pending,
                    originalPayload.AtkValues, originalPayload.StringArrayValues, pending,
                    sourceLanguage, scope.TargetLanguageCode, this.HandlerTranslationService, resolution)
                    .ConfigureAwait(false);
                if (!missing.HasValue)
                {
                    return (DbFirstGameWindowPayload?)null;
                }

                foreach (var key in pending.Keys)
                {
                    result.TextNodes[key] = missing.Value.TextNodes[key];
                }
            }

            return result;
        }).ConfigureAwait(false);

        return translated.HasValue && await this.PersistResolvedGameWindowPayloadAsync(
            scope, sourceOperation, originalPayload, translated.Value, null).ConfigureAwait(false);
    }

    /// <summary>Reuses unchanged labels and titles across pages, never a different selection's summary.</summary>
    private void ReuseReplayLabels(
        TranslationReuseScope scope,
        string? version,
        Dictionary<string, string> pending,
        SortedDictionary<string, string> translated)
    {
        foreach (var row in GameWindowCacheManager.GetCandidates(this.AddonName, scope, version))
        {
            if (!TryParseSerializedPayload(row.OriginalWindowStrings, out var source) ||
                !TryParseSerializedPayload(row.TranslatedWindowStrings, out var target))
            {
                continue;
            }

            foreach (var (key, text) in source.TextNodes)
            {
                if (key != "35:0" && pending.TryGetValue(key, out var current) && current == text &&
                    target.TextNodes.TryGetValue(key, out var replacement) && !string.IsNullOrWhiteSpace(replacement))
                {
                    translated[key] = replacement;
                    pending.Remove(key);
                }
            }

            if (pending.Count == 0)
            {
                break;
            }
        }
    }

    /// <summary>Reuses exact quest text without overwriting the journal with replay-specific prose.</summary>
    internal static void ReuseQuest(
        QuestPlate? row,
        string titleKey,
        Dictionary<string, string> pending,
        SortedDictionary<string, string> translated)
    {
        if (row == null || row.QuestName != pending[titleKey])
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(row.TranslatedQuestName))
        {
            translated[titleKey] = row.TranslatedQuestName;
            pending.Remove(titleKey);
        }

        const string summaryKey = "35:0";
        if (titleKey != "10:0" || !pending.TryGetValue(summaryKey, out var summary))
        {
            return;
        }

        var body = row.TryGetTranslatedSummaryText(null, summary, out var canonical)
            ? canonical
            : row.OriginalQuestMessage?.ReplaceLineEndings("\n") == summary.ReplaceLineEndings("\n")
                ? row.TranslatedQuestMessage
                : null;
        if (!string.IsNullOrWhiteSpace(body))
        {
            translated[summaryKey] = body;
            pending.Remove(summaryKey);
        }
    }
}

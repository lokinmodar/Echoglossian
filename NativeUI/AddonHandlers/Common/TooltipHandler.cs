// <copyright file="TooltipHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.AddonHandlers.Toasts;
using Echoglossian.NativeUI.Helpers;
using Echoglossian.UIOverlays.TranslationOverlay;
using Newtonsoft.Json;
using System.Security.Cryptography;
using System.Text;
using Lumina.Text.ReadOnly;

namespace Echoglossian.NativeUI.AddonHandlers.Common;

/// <summary>
///     Handles DB-first translation for the Tooltip addon.
/// </summary>
internal sealed unsafe class TooltipHandler : DbFirstGameWindowAddonHandler
{
    private const int MinimumTooltipBackgroundHorizontalPadding = 8;
    private const int MinimumTooltipBackgroundVerticalPadding = 5;
    private readonly Dictionary<string, (NativeTextNodeLayoutSnapshot Layout, string Text)>
        appliedLayoutSnapshots = new(StringComparer.Ordinal);
    private readonly Func<string, SourceClientLanguage, Action?, QuestTooltipTextResolution>
        resolveQuestTooltipText;
    private readonly Func<TooltipText, TooltipText?> findTooltipText;
    private readonly Func<TooltipText, IReadOnlyList<TooltipText>>
        findTooltipTextCandidates;
    private readonly Func<TooltipText, Func<Action, bool>, Task<string>> insertTooltipTextAsync;
    private readonly TooltipAddonAnchoredOverlayRuntime
        tooltipAddonAnchoredOverlayRuntime;
    private readonly TranslationOverlay tooltipAddonOverlay;
    private readonly Func<bool> ensureTooltipProjection;
    private bool nativeTooltipHiddenByOverlay;

    /// <summary>
    ///     Initializes a new instance of the <see cref="TooltipHandler" />
    ///     class.
    /// </summary>
    /// <param name="configuration">The plugin configuration.</param>
    /// <param name="hoverTooltipManager">The shared hover-tooltip manager.</param>
    /// <param name="translationService">The translation service.</param>
    /// <param name="tooltipAddonOverlay">
    ///     The shared anchored overlay surface for the Tooltip addon.
    /// </param>
    /// <param name="tooltipAddonAnchoredOverlayRuntime">
    ///     The Tooltip addon anchored overlay state runtime.
    /// </param>
    /// <param name="resolveQuestTooltipText">
    ///     Resolves map-marker quest titles through the canonical QuestPlate
    ///     cache-first path.
    /// </param>
    /// <param name="findTooltipText">Resolves a persisted Tooltip payload.</param>
    /// <param name="findTooltipTextCandidates">
    ///     Resolves candidate Tooltip payloads for canonical original
    ///     recovery.
    /// </param>
    /// <param name="insertTooltipTextAsync">
    ///     Persists a Tooltip payload asynchronously.
    /// </param>
    /// <param name="ensureTooltipProjection">Starts a retry if the persisted projection is unavailable.</param>
    public TooltipHandler(
        Config configuration,
        HoverTooltipManager hoverTooltipManager,
        TranslationService translationService,
        TranslationOverlay tooltipAddonOverlay,
        TooltipAddonAnchoredOverlayRuntime tooltipAddonAnchoredOverlayRuntime,
        Func<string, SourceClientLanguage, Action?, QuestTooltipTextResolution>
            resolveQuestTooltipText,
        Func<TooltipText, TooltipText?> findTooltipText,
        Func<TooltipText, IReadOnlyList<TooltipText>> findTooltipTextCandidates,
        Func<TooltipText, Func<Action, bool>, Task<string>> insertTooltipTextAsync,
        Func<bool>? ensureTooltipProjection = null)
        : base(
            addonName: "Tooltip",
            config: configuration,
            hoverTooltipManager: hoverTooltipManager,
            translationService: translationService,
            enabledSelector: static configuration => configuration.TranslateTooltipAddon,
            useAtkValues: false,
            useTextNodes: true,
            displayModeSelector: static configuration =>
                configuration.TooltipAddonTranslationDisplayMode)
    {
        this.tooltipAddonOverlay = tooltipAddonOverlay;
        this.tooltipAddonAnchoredOverlayRuntime =
            tooltipAddonAnchoredOverlayRuntime;
        this.resolveQuestTooltipText = resolveQuestTooltipText;
        this.findTooltipText = findTooltipText;
        this.findTooltipTextCandidates = findTooltipTextCandidates;
        this.insertTooltipTextAsync = insertTooltipTextAsync;
        this.ensureTooltipProjection = ensureTooltipProjection ?? (static () => true);
        this.RegisterHandler(AddonEvent.PostShow, this.OnTooltipShown);
    }

    /// <inheritdoc />
    protected override List<nint> ResolveTextNodeAddresses(AtkUnitBase* addon)
    {
        return AddonTextNodeResolvers.ResolveReadableTextNodes(addon);
    }

    /// <inheritdoc />
    protected override bool ShouldRefreshAppliedStateOnPreDraw()
    {
        return false;
    }

    /// <inheritdoc />
    protected override void OnLifecycleEvent(AddonEvent evt, AddonArgs args)
    {
        if (!ShouldDeferNativeRefreshUntilPreDraw(evt))
        {
            base.OnLifecycleEvent(evt, args);
            return;
        }

        var addon = args.Addon.Address == IntPtr.Zero
            ? ResolveTooltipAddonInstance()
            : (AtkUnitBase*)args.Addon.Address;
        this.ClearAnchoredOverlay(addon, "before-native-refresh");
        if (addon != null)
        {
            this.RestoreAppliedLayoutSnapshots(addon, requireAppliedText: true);
        }
        else
        {
            this.appliedLayoutSnapshots.Clear();
        }

        this.RequestPreDrawRefresh();
    }

    /// <summary>
    ///     Determines whether Tooltip capture must wait until the game has
    ///     completed the native refresh that follows the lifecycle callback.
    /// </summary>
    /// <param name="evt">The lifecycle event being dispatched.</param>
    /// <returns>
    ///     <see langword="true" /> when the event runs before a native payload
    ///     repaint; otherwise <see langword="false" />.
    /// </returns>
    internal static bool ShouldDeferNativeRefreshUntilPreDraw(AddonEvent evt)
    {
        return evt is AddonEvent.PreRefresh or AddonEvent.PreRequestedUpdate;
    }

    /// <summary>Requests capture when the tooltip is shown for a new hover.</summary>
    /// <param name="evt">The tooltip lifecycle event.</param>
    /// <param name="args">The tooltip lifecycle arguments.</param>
    private void OnTooltipShown(AddonEvent evt, AddonArgs args)
    {
        this.RequestPreDrawRefresh();
    }

    /// <inheritdoc />
    protected override void OnPreDrawEvent(AddonEvent evt, AddonArgs args)
    {
        var addon = ResolveTooltipAddonInstance();
        var temporarilyRestoredVisibility = false;
        if (this.nativeTooltipHiddenByOverlay &&
            addon != null &&
            !addon->IsVisible)
        {
            addon->IsVisible = true;
            temporarilyRestoredVisibility = true;
        }

        base.OnPreDrawEvent(evt, args);

        addon = ResolveTooltipAddonInstance();
        if (!this.HandlerConfig.TranslateTooltipAddon)
        {
            this.ClearAnchoredOverlay(addon, "pre-draw-translation-disabled");
            return;
        }

        if (addon == null)
        {
            this.ClearAnchoredOverlay(
                addon: null,
                reason: "pre-draw-addon-unavailable");
            return;
        }

        if (!TooltipAddonAnchoredOverlayPresentationPolicy.UsesAnchoredOverlay(
                this.HandlerConfig.TooltipAddonTranslationDisplayMode,
                this.HandlerConfig.OverlayOnlyLanguage))
        {
            this.ClearAnchoredOverlay(addon, "pre-draw-anchored-overlay-disabled");
            return;
        }

        if (!this.HandlerConfig.TooltipAddonHideNativeTooltipWhenOverlayActive)
        {
            if (this.nativeTooltipHiddenByOverlay)
            {
                addon->IsVisible = true;
                this.nativeTooltipHiddenByOverlay = false;
            }

            return;
        }

        if (temporarilyRestoredVisibility &&
            this.nativeTooltipHiddenByOverlay)
        {
            addon->IsVisible = false;
        }
    }

    /// <inheritdoc />
    protected override void OnCleanupEvent(AddonEvent evt, AddonArgs args)
    {
        base.OnCleanupEvent(evt, args);
        this.ClearAnchoredOverlay(ResolveTooltipAddonInstance());
        this.appliedLayoutSnapshots.Clear();
    }

    /// <inheritdoc />
    public override void OnPluginUnload()
    {
        base.OnPluginUnload();
        this.ClearAnchoredOverlay(ResolveTooltipAddonInstance());
        this.appliedLayoutSnapshots.Clear();
    }

    /// <inheritdoc />
    private protected override string NormalizeCapturedTextNode(
        AtkTextNode* textNode,
        string visibleText)
    {
        var normalizedVisibleText =
            TooltipTextNormalizationHelper.NormalizeForCapture(visibleText);
        return ResolvePreferredCaptureText(textNode, normalizedVisibleText);
    }

    /// <inheritdoc />
    protected override SortedDictionary<string, string> NormalizeCapturedTextNodes(
        SortedDictionary<string, string> capturedTextNodes)
    {
        return this.CurrentRuntimeState is { } state
            ? TooltipPayloadRecoveryHelper.CanonicalizeLiveTextNodes(
                capturedTextNodes,
                state.OriginalPayload.TextNodes,
                state.TranslatedPayload.TextNodes)
            : capturedTextNodes;
    }

    /// <inheritdoc />
    private protected override string GetGameWindowPayloadIdentity(
        DbFirstGameWindowPayload payload,
        string serializedPayload)
    {
        if (payload.TextNodes.Count != 1)
        {
            return serializedPayload;
        }

        var node = payload.TextNodes.First();
        var canonical = TooltipSemanticLineHelper.CanonicalizeFateStatus(node.Value);
        return string.Equals(node.Value, canonical, StringComparison.Ordinal)
            ? serializedPayload
            : (payload with
            {
                TextNodes = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    [node.Key] = canonical,
                },
            }).Serialize();
    }

    /// <inheritdoc />
    private protected override bool TryProjectUpdatedLivePayload(
        DbFirstGameWindowPayload livePayload,
        DbFirstGameWindowRuntimeState previous,
        out DbFirstGameWindowPayload original,
        out DbFirstGameWindowPayload translated)
    {
        original = DbFirstGameWindowPayload.Empty;
        translated = DbFirstGameWindowPayload.Empty;
        if (livePayload.TextNodes.Count != 1 ||
            previous.OriginalPayload.TextNodes.Count != 1 ||
            previous.TranslatedPayload.TextNodes.Count != 1)
        {
            return false;
        }

        var node = livePayload.TextNodes.First();
        if (!previous.OriginalPayload.TextNodes.TryGetValue(node.Key, out var previousOriginal) ||
            !previous.TranslatedPayload.TextNodes.TryGetValue(node.Key, out var previousTranslation) ||
            !TooltipSemanticLineHelper.TryReuseFateStatus(
                node.Value, previousOriginal, previousTranslation, out var sourceText, out var targetText))
        {
            return false;
        }

        original = livePayload with
        {
            TextNodes = new SortedDictionary<string, string>(StringComparer.Ordinal) { [node.Key] = sourceText },
        };
        translated = livePayload with
        {
            TextNodes = new SortedDictionary<string, string>(StringComparer.Ordinal) { [node.Key] = targetText },
        };
        return true;
    }

    /// <inheritdoc />
    private protected override bool TryResolveSupplementalOriginalPayload(
        SourceClientLanguage sourceLanguage,
        DbFirstGameWindowPayload livePayload,
        out DbFirstGameWindowPayload originalPayload)
    {
        originalPayload = DbFirstGameWindowPayload.Empty;
        var candidates = this.BuildRecoveryCandidates(
            sourceLanguage,
            livePayload);
        return TooltipPayloadRecoveryHelper.TryRecoverOriginalPayload(
            livePayload,
            candidates,
            out originalPayload);
    }

    /// <inheritdoc />
    private protected override bool TryResolveSupplementalTranslatedPayload(
        SourceClientLanguage sourceLanguage,
        DbFirstGameWindowPayload originalPayload,
        out DbFirstGameWindowPayload translatedPayload)
    {
        translatedPayload = DbFirstGameWindowPayload.Empty;
        if (this.TryResolveQuestTooltipPayload(
                sourceLanguage,
                originalPayload,
                requestRefreshWhenReady: true,
                out translatedPayload,
                out var waitForQuestTitle))
        {
            return true;
        }

        if (waitForQuestTitle)
        {
            return false;
        }

        var scope = new TranslationReuseScope(
            sourceLanguage.PersistenceCode,
            RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(
                this.HandlerConfig.Lang),
            this.GetOperationTranslationEngineId(),
            this.HandlerConfig.TranslateAlreadyTranslatedTexts);
        var lookup = this.CreateTooltipText(
            scope,
            originalPayload,
            translatedPayload: null);
        var storedPayload = this.findTooltipText(lookup);
        if (storedPayload == null &&
            originalPayload.TextNodes.Count == 1 &&
            originalPayload.TextNodes.Values.Any(text => text != TooltipSemanticLineHelper.CanonicalizeFateStatus(text)))
        {
            storedPayload = this.findTooltipText(this.CreateTooltipText(
                scope,
                originalPayload,
                translatedPayload: null,
                canonicalizeFateStatus: false));
        }

        if (storedPayload == null ||
            !TryProjectStoredPayload(
                originalPayload,
                storedPayload.TranslatedTextsAsText,
                out translatedPayload))
        {
            translatedPayload = DbFirstGameWindowPayload.Empty;
            return false;
        }

        return true;
    }

    /// <inheritdoc />
    private protected override Task<bool> TranslateAndPersistGameWindowPayloadAsync(
        TranslationReuseScope scope,
        DbFirstSourceOperation sourceOperation,
        SourceClientLanguage sourceLanguage,
        DbFirstGameWindowPayload originalPayload)
    {
        if (!scope.TranslationEngine.HasValue)
        {
            return Task.FromResult(false);
        }

        var flattenedTextNodes = TooltipSemanticLineHelper
            .FlattenTextNodesForTranslation(originalPayload.TextNodes);
        var translatorResolution = this.HandlerTranslationService
            .CaptureTranslatorResolution(
                scope.TranslationEngine.Value,
                TranslationSurfaceGroup.Default);
        return GenericAddonHandlerHelper
            .TranslatePayloadAsync(
                originalPayload.AtkValues,
                originalPayload.StringArrayValues,
                flattenedTextNodes,
                originalPayload.AtkValues,
                originalPayload.StringArrayValues,
                flattenedTextNodes,
                sourceLanguage,
                scope.TargetLanguageCode,
                this.HandlerTranslationService,
                translatorResolution)
            .ContinueWith(
                task =>
                {
                    if (task.Status != TaskStatus.RanToCompletion ||
                        !task.Result.HasValue ||
                        !TooltipSemanticLineHelper.TryRebuildTranslatedTextNodes(
                            originalPayload.TextNodes,
                            task.Result.Value.TextNodes,
                            out var rebuiltTextNodes))
                    {
                        return Task.FromResult(false);
                    }

                    var translatedPayload = new DbFirstGameWindowPayload(
                        task.Result.Value.AtkValues,
                        task.Result.Value.StringArrayValues,
                        rebuiltTextNodes);
                    translatedPayload = this.NormalizeResolvedTranslatedPayload(
                        sourceLanguage,
                        originalPayload,
                        translatedPayload);
                    if (!this.ShouldAcceptResolvedTranslatedPayload(
                            originalPayload,
                            translatedPayload))
                    {
                        return Task.FromResult(false);
                    }

                    return this.PersistResolvedGameWindowPayloadAsync(
                        scope,
                        sourceOperation,
                        originalPayload,
                        translatedPayload,
                        this.GetPersistedGameWindowClassJobId(
                            originalPayload,
                            translatedPayload));
                },
                TaskScheduler.Default).Unwrap();
    }

    /// <inheritdoc />
    private protected override bool ShouldQueueNewGameWindowTranslation(
        TranslationReuseScope scope,
        DbFirstSourceOperation sourceOperation,
        SourceClientLanguage sourceLanguage,
        DbFirstGameWindowPayload originalPayload,
        bool retryCoolingDown)
    {
        _ = this.TryResolveQuestTooltipPayload(
            sourceLanguage,
            originalPayload,
            requestRefreshWhenReady: false,
            out _,
            out var waitForQuestTitle);
        if (waitForQuestTitle)
        {
            return false;
        }

        if (retryCoolingDown || !this.ensureTooltipProjection())
        {
            return false;
        }

        var candidates = this.BuildRecoveryCandidates(
            sourceLanguage,
            originalPayload);
        if (TooltipPayloadRecoveryHelper.HasTranslatedSlotEvidence(
                originalPayload,
                candidates))
        {
            return false;
        }

        return true;
    }

    /// <inheritdoc />
    private protected override bool ShouldAcceptResolvedTranslatedPayload(
        DbFirstGameWindowPayload originalPayload,
        DbFirstGameWindowPayload translatedPayload)
    {
        return TooltipSemanticLineHelper.HasCompatibleSemanticLineStructure(
            originalPayload.TextNodes,
            translatedPayload.TextNodes);
    }

    /// <inheritdoc />
    protected override bool ShouldRestoreStaleTranslatedTextNodesOnPayloadChange()
    {
        return true;
    }

    /// <inheritdoc />
    private protected override bool AfterRestoreStaleTranslatedTextNodes(
        AtkUnitBase* addon,
        bool restoredStaleText)
    {
        if (this.appliedLayoutSnapshots.Count == 0)
        {
            return false;
        }

        this.ClearAnchoredOverlay(addon);
        if (!restoredStaleText)
        {
            this.RestoreAppliedLayoutSnapshots(
                addon,
                restoreLayout: false);
            return false;
        }

        this.RestoreAppliedLayoutSnapshots(addon);
        return true;
    }

    /// <inheritdoc />
    private protected override bool ShouldPersistNewGameWindowPayload(
        DbFirstGameWindowPayload originalPayload,
        DbFirstGameWindowPayload translatedPayload)
    {
        return Echoglossian.ShouldSaveToDB(JsonConvert.SerializeObject(
            GetOrderedTextNodes(translatedPayload.TextNodes).Select(pair => pair.Value)));
    }

    /// <inheritdoc />
    private protected override bool ShouldPersistNewGameWindowPayload(
        SourceClientLanguage sourceLanguage,
        DbFirstGameWindowPayload originalPayload,
        DbFirstGameWindowPayload translatedPayload)
    {
        _ = this.TryResolveQuestTooltipPayload(
            sourceLanguage,
            originalPayload,
            requestRefreshWhenReady: false,
            out _,
            out var isQuestMarker);
        return !isQuestMarker &&
               this.ShouldPersistNewGameWindowPayload(
                   originalPayload,
                   translatedPayload);
    }

    /// <inheritdoc />
    private protected override Task<bool>? PersistDedicatedPayloadAsync(
        TranslationReuseScope scope,
        DbFirstGameWindowPayload originalPayload,
        DbFirstGameWindowPayload translatedPayload,
        Func<Action, bool> publishIfCurrent)
    {
        var row = this.CreateTooltipText(
            scope,
            originalPayload,
            translatedPayload);
        var existing = this.findTooltipText(row);
        if (existing != null &&
            existing.GameVersion == row.GameVersion &&
            existing.TranslationEngine == row.TranslationEngine &&
            existing.OriginalTextsAsText == row.OriginalTextsAsText &&
            existing.TranslatedTextsAsText == row.TranslatedTextsAsText)
        {
            return Task.FromResult(true);
        }

        return CompleteDedicatedPersistenceAsync(this.insertTooltipTextAsync(row, publishIfCurrent));
    }

    /// <inheritdoc />
    private protected override bool TryApplyCustomTextNodePayload(
        AtkUnitBase* addon,
        DbFirstGameWindowPayload sourcePayload,
        DbFirstGameWindowPayload targetPayload)
    {
        this.ClearAnchoredOverlay(addon);
        var ordinalsByNodeId = new Dictionary<uint, int>();

        foreach (var nodeAddress in this.ResolveTextNodeAddresses(addon))
        {
            var textNode = (AtkTextNode*)nodeAddress;
            if (textNode == null ||
                !this.IsEffectivelyVisible((AtkResNode*)textNode))
            {
                continue;
            }

            var textNodeKey = DbFirstTextNodeKeyAllocator.ConsumeVisibleNode(
                ordinalsByNodeId,
                textNode->AtkResNode.NodeId);
            if (!sourcePayload.TextNodes.TryGetValue(
                    textNodeKey,
                    out var sourceText) ||
                !targetPayload.TextNodes.TryGetValue(
                    textNodeKey,
                    out var targetText))
            {
                continue;
            }

            var currentText = this.ReadTextNode(textNode);
            if (!ShouldApplyNativeTextReplacement(currentText, targetText))
            {
                continue;
            }

            var sourceTextPayload =
                ReadableSeStringPayloadHelper.TryCaptureMatchingTooltipPayload(
                    textNode,
                    sourceText);
            var replacementPayload =
                ReadableSeStringPayloadHelper.ProjectTooltipReadablePayloadBytes(
                    sourceTextPayload,
                    sourceText,
                    targetText);
            var layoutSnapshot =
                NativeTextNodeLayoutHelper.ApplyTextReplacementWithInferredReflow(
                    addon,
                    textNode,
                    targetText,
                    allowWidthGrowth: true,
                    minimumSecondaryHorizontalPadding:
                    MinimumTooltipBackgroundHorizontalPadding,
                    minimumSecondaryVerticalPadding:
                    MinimumTooltipBackgroundVerticalPadding,
                    replacementPayload: replacementPayload,
                    preferCompactWrappedHeight: true,
                    preferExactDetachedContainerGeometry: true);
            if (layoutSnapshot != null)
            {
                this.appliedLayoutSnapshots[textNodeKey] = (layoutSnapshot, targetText);
            }
        }

        return true;
    }

    /// <summary>
    ///     Determines whether native Tooltip text still requires replacement.
    ///     Game-owned wrap payloads are presentation details and must not cause
    ///     an otherwise identical value to be rewritten and reflowed.
    /// </summary>
    /// <param name="currentText">The current native text.</param>
    /// <param name="targetText">The desired semantic text.</param>
    /// <returns>
    ///     <see langword="true" /> when the semantic values differ; otherwise
    ///     <see langword="false" />.
    /// </returns>
    internal static bool ShouldApplyNativeTextReplacement(
        string currentText,
        string targetText)
    {
        return !string.Equals(
            NativeTextComparisonNormalizationHelper.NormalizeForComparison(
                currentText),
            NativeTextComparisonNormalizationHelper.NormalizeForComparison(
                targetText),
            StringComparison.Ordinal);
    }

    /// <summary>
    ///     Resolves a single-node quest-marker Tooltip without consulting or
    ///     populating the generic TooltipText translation store.
    /// </summary>
    /// <param name="sourceLanguage">The operation-captured source language.</param>
    /// <param name="originalPayload">The original Tooltip payload.</param>
    /// <param name="requestRefreshWhenReady">
    ///     Whether an asynchronous cache publication should request one fresh
    ///     pre-draw resolution pass.
    /// </param>
    /// <param name="translatedPayload">
    ///     Receives the canonical QuestPlate-backed translation when ready.
    /// </param>
    /// <param name="waitForQuestTitle">
    ///     Receives whether the canonical title is pending or resolved.
    /// </param>
    /// <returns>
    ///     <see langword="true" /> when a committed translated payload is
    ///     ready; otherwise <see langword="false" />.
    /// </returns>
    private bool TryResolveQuestTooltipPayload(
        SourceClientLanguage sourceLanguage,
        DbFirstGameWindowPayload originalPayload,
        bool requestRefreshWhenReady,
        out DbFirstGameWindowPayload translatedPayload,
        out bool waitForQuestTitle)
    {
        translatedPayload = DbFirstGameWindowPayload.Empty;
        waitForQuestTitle = false;
        if (originalPayload.TextNodes.Count != 1)
        {
            return false;
        }

        var sourceNode = originalPayload.TextNodes.Single();
        var resolution = this.resolveQuestTooltipText(
            sourceNode.Value,
            sourceLanguage,
            requestRefreshWhenReady ? this.RequestPreDrawRefresh : null);
        waitForQuestTitle = resolution.IsQuestMarker && !resolution.AllowsGenericFallback;
        if (!resolution.IsQuestMarker ||
            string.IsNullOrWhiteSpace(resolution.TranslatedText))
        {
            return false;
        }

        translatedPayload = new DbFirstGameWindowPayload(
            originalPayload.AtkValues,
            originalPayload.StringArrayValues,
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                [sourceNode.Key] = resolution.TranslatedText,
            });
        return true;
    }

    /// <inheritdoc />
    private protected override bool TryRegisterCustomHoverTooltips(
        AtkUnitBase* addon,
        DbFirstGameWindowPayload originalPayload,
        DbFirstGameWindowPayload translatedPayload,
        JournalTranslationDisplayMode displayMode)
    {
        if (!TooltipAddonAnchoredOverlayPresentationPolicy.UsesAnchoredOverlay(
                displayMode,
                this.HandlerConfig.OverlayOnlyLanguage))
        {
            OverlayPublicationDiagnostics.Log(
                "TooltipAddonOverlayDiag",
                "register-skip",
                $"{displayMode}|{this.HandlerConfig.OverlayOnlyLanguage}",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{displayMode}|{this.HandlerConfig.OverlayOnlyLanguage}"),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"displayMode={displayMode} overlayOnlyLanguage={this.HandlerConfig.OverlayOnlyLanguage} " +
                    $"nativeHiddenByOverlay={this.nativeTooltipHiddenByOverlay}"));
            this.ClearAnchoredOverlay(addon, "register-anchored-overlay-disabled");
            return false;
        }

        if (!this.TryBuildTooltipAddonOverlayFrame(addon, out var frame))
        {
            this.ClearAnchoredOverlay(addon, "register-frame-build-failed");
            return true;
        }

        var originalBody = BuildTooltipOverlayBody(originalPayload);
        var translatedBody = BuildTooltipOverlayBody(translatedPayload);
        var showsOriginalOverlayText =
            TooltipAddonAnchoredOverlayPresentationPolicy.ShowsOriginalOverlayText(
                displayMode,
                this.HandlerConfig.OverlayOnlyLanguage);
        var overlayBody =
            TooltipAddonAnchoredOverlayPresentationPolicy.SelectOverlayBody(
                displayMode,
                this.HandlerConfig.OverlayOnlyLanguage,
                originalBody,
                translatedBody);
        var richOriginalTextPresentation = showsOriginalOverlayText
            ? this.TryBuildTooltipAddonRichOriginalTextPresentation(
                addon,
                originalPayload,
                originalBody)
            : null;
        if (string.IsNullOrWhiteSpace(overlayBody))
        {
            OverlayPublicationDiagnostics.Log(
                "TooltipAddonOverlayDiag",
                "register-empty-body",
                $"{displayMode}|{this.HandlerConfig.OverlayOnlyLanguage}",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{displayMode}|{this.HandlerConfig.OverlayOnlyLanguage}|" +
                    $"{OverlayPublicationDiagnostics.BuildPreview(originalBody)}|" +
                    $"{OverlayPublicationDiagnostics.BuildPreview(translatedBody)}"),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"displayMode={displayMode} overlayOnlyLanguage={this.HandlerConfig.OverlayOnlyLanguage} " +
                    $"originalLen={originalBody.Length} originalPreview='{OverlayPublicationDiagnostics.BuildPreview(originalBody)}' " +
                    $"translatedLen={translatedBody.Length} translatedPreview='{OverlayPublicationDiagnostics.BuildPreview(translatedBody)}'"));
            this.ClearAnchoredOverlay(addon, "register-overlay-body-empty");
            return true;
        }

        OverlayPublicationDiagnostics.Log(
            "TooltipAddonOverlayDiag",
            "register-publish",
            $"{displayMode}|{OverlayPublicationDiagnostics.BuildPreview(overlayBody)}",
            string.Create(
                CultureInfo.InvariantCulture,
                $"{displayMode}|{this.HandlerConfig.OverlayOnlyLanguage}|" +
                $"{showsOriginalOverlayText}|" +
                $"{this.HandlerConfig.TooltipAddonHideNativeTooltipWhenOverlayActive}|" +
                $"{richOriginalTextPresentation != null}|" +
                $"{OverlayPublicationDiagnostics.BuildPreview(overlayBody)}|" +
                $"{OverlayPublicationDiagnostics.RoundVector(frame.Position).X:0},{OverlayPublicationDiagnostics.RoundVector(frame.Position).Y:0}|" +
                $"{OverlayPublicationDiagnostics.RoundVector(frame.Size).X:0},{OverlayPublicationDiagnostics.RoundVector(frame.Size).Y:0}|" +
                $"{frame.NativeScale:0.##}|{frame.NativeVisible}"),
            string.Create(
                CultureInfo.InvariantCulture,
                $"displayMode={displayMode} overlayOnlyLanguage={this.HandlerConfig.OverlayOnlyLanguage} " +
                $"showsOriginal={showsOriginalOverlayText} " +
                $"hideNativeWhenOverlayActive={this.HandlerConfig.TooltipAddonHideNativeTooltipWhenOverlayActive} " +
                $"richOriginalPresentationReady={richOriginalTextPresentation != null} " +
                $"framePos={OverlayPublicationDiagnostics.FormatVector(frame.Position)} frameSize={OverlayPublicationDiagnostics.FormatVector(frame.Size)} " +
                $"frameNativeScale={frame.NativeScale:0.##} frameNativeVisible={frame.NativeVisible} " +
                $"bodyLen={overlayBody.Length} preview='{OverlayPublicationDiagnostics.BuildPreview(overlayBody)}'"));
        this.tooltipAddonAnchoredOverlayRuntime.Publish(
            this.tooltipAddonOverlay,
            frame,
            overlayBody,
            showsOriginalOverlayText,
            richOriginalTextPresentation,
            renderScaleAdjustment: 1f);

        if (this.HandlerConfig.TooltipAddonHideNativeTooltipWhenOverlayActive)
        {
            addon->IsVisible = false;
            this.nativeTooltipHiddenByOverlay = true;
        }
        else
        {
            if (this.nativeTooltipHiddenByOverlay)
            {
                addon->IsVisible = true;
            }

            this.nativeTooltipHiddenByOverlay = false;
        }

        return true;
    }

    /// <summary>
    ///     Tries to build one combined rich original-text presentation for the
    ///     anchored Tooltip overlay from the live native text nodes.
    /// </summary>
    /// <param name="addon">The live Tooltip addon.</param>
    /// <param name="originalPayload">The canonical original payload.</param>
    /// <param name="originalBody">The plain original overlay body.</param>
    /// <returns>
    ///     The combined rich original presentation, or <see langword="null" />
    ///     when one or more source segments could not be captured safely.
    /// </returns>
    private RichOriginalTextPresentation? TryBuildTooltipAddonRichOriginalTextPresentation(
        AtkUnitBase* addon,
        DbFirstGameWindowPayload originalPayload,
        string originalBody)
    {
        if (addon == null ||
            string.IsNullOrWhiteSpace(originalBody) ||
            originalPayload.TextNodes.Count == 0)
        {
            return null;
        }

        var capturedPayloads = new Dictionary<string, byte[]>(
            StringComparer.Ordinal);
        var ordinalsByNodeId = new Dictionary<uint, int>();
        foreach (var nodeAddress in this.ResolveTextNodeAddresses(addon))
        {
            var textNode = (AtkTextNode*)nodeAddress;
            if (textNode == null ||
                !this.IsEffectivelyVisible((AtkResNode*)textNode))
            {
                continue;
            }

            var nodeKey = DbFirstTextNodeKeyAllocator.ConsumeVisibleNode(
                ordinalsByNodeId,
                textNode->AtkResNode.NodeId);
            if (!originalPayload.TextNodes.TryGetValue(nodeKey, out var expectedText) ||
                string.IsNullOrWhiteSpace(expectedText))
            {
                continue;
            }

            var payload = ReadableSeStringPayloadHelper.TryCaptureMatchingPayload(
                textNode,
                expectedText);
            if (payload == null || payload.Length == 0)
            {
                return null;
            }

            capturedPayloads[nodeKey] = payload;
        }

        var orderedPayloads = new List<byte[]?>(originalPayload.TextNodes.Count);
        foreach (var (nodeKey, _) in GetOrderedTextNodes(originalPayload.TextNodes))
        {
            if (!capturedPayloads.TryGetValue(nodeKey, out var payload) ||
                payload.Length == 0)
            {
                return null;
            }

            orderedPayloads.Add(payload);
        }

        return TooltipAddonRichOriginalTextPresentationFactory.Create(
            originalBody,
            orderedPayloads);
    }

    /// <summary>
    ///     Prefers the original source text when the visible Tooltip text only
    ///     differs by wrap markers or inline formatting payloads, but keeps the
    ///     live visible text once the game is already showing translated
    ///     content.
    /// </summary>
    /// <param name="textNode">The live Tooltip text node.</param>
    /// <param name="normalizedVisibleText">The normalized visible text.</param>
    /// <returns>The preferred semantic capture text.</returns>
    private static string ResolvePreferredCaptureText(
        AtkTextNode* textNode,
        string normalizedVisibleText)
    {
        if (string.IsNullOrWhiteSpace(normalizedVisibleText))
        {
            return string.Empty;
        }

        var normalizedSourceText = ReadNormalizedSourceText(textNode);
        if (string.IsNullOrWhiteSpace(normalizedSourceText))
        {
            return normalizedVisibleText;
        }

        var comparisonVisibleText =
            NativeTextComparisonNormalizationHelper.NormalizeForComparison(
                normalizedVisibleText);
        var comparisonSourceText =
            NativeTextComparisonNormalizationHelper.NormalizeForComparison(
                normalizedSourceText);
        if (string.IsNullOrWhiteSpace(comparisonVisibleText) ||
            string.IsNullOrWhiteSpace(comparisonSourceText))
        {
            return normalizedVisibleText;
        }

        return string.Equals(
                   comparisonVisibleText,
                   comparisonSourceText,
                   StringComparison.Ordinal) ||
               comparisonVisibleText.Contains(
                   comparisonSourceText,
                   StringComparison.Ordinal) ||
               comparisonSourceText.Contains(
                   comparisonVisibleText,
                   StringComparison.Ordinal)
            ? normalizedSourceText
            : normalizedVisibleText;
    }

    /// <summary>
    ///     Reads the original Tooltip source text without live wrap markers so
    ///     capture can persist a semantic source string when the live text is
    ///     still game-owned.
    /// </summary>
    /// <param name="textNode">The live Tooltip text node.</param>
    /// <returns>The normalized source text, or an empty string.</returns>
    private static string ReadNormalizedSourceText(AtkTextNode* textNode)
    {
        if (textNode == null)
        {
            return string.Empty;
        }

        try
        {
            var sourceText = textNode->OriginalTextPointer
                .AsReadOnlySeStringSpan()
                .ExtractText();
            return TooltipTextNormalizationHelper.NormalizeForCapture(sourceText);
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <inheritdoc />
    private protected override void AfterRestorePayload(
        AtkUnitBase* addon,
        DbFirstGameWindowPayload translatedPayload,
        DbFirstGameWindowPayload originalPayload)
    {
        this.ClearAnchoredOverlay(addon, "after-restore-payload");
        this.RestoreAppliedLayoutSnapshots(addon);
    }

    /// <summary>
    ///     Builds one dedicated Tooltip persistence row from the ordered
    ///     visible text-node payload.
    /// </summary>
    /// <param name="scope">The immutable source, target, and engine scope.</param>
    /// <param name="originalPayload">The ordered original-facing payload.</param>
    /// <param name="translatedPayload">The optional ordered translated payload.</param>
    /// <param name="canonicalizeFateStatus">Whether the row identity ignores live timer and progress values.</param>
    /// <returns>The dedicated Tooltip row.</returns>
    private TooltipText CreateTooltipText(
        TranslationReuseScope scope,
        DbFirstGameWindowPayload originalPayload,
        DbFirstGameWindowPayload? translatedPayload,
        bool canonicalizeFateStatus = true)
    {
        var originalTextsAsText = JsonConvert.SerializeObject(
            GetOrderedTextNodes(originalPayload.TextNodes)
                .Select(pair => canonicalizeFateStatus
                    ? TooltipSemanticLineHelper.CanonicalizeFateStatus(pair.Value)
                    : pair.Value));
        return new TooltipText
        {
            AddonName = this.AddonName,
            OriginalTextsAsText = originalTextsAsText,
            OriginalLang = scope.SourceLanguageCode,
            TranslatedTextsAsText = translatedPayload.HasValue
                ? JsonConvert.SerializeObject(
                    GetOrderedTextNodes(translatedPayload.Value.TextNodes)
                        .Select(pair => canonicalizeFateStatus
                            ? TooltipSemanticLineHelper.CanonicalizeFateStatus(pair.Value)
                            : pair.Value))
                : string.Empty,
            TranslationLang = scope.TargetLanguageCode,
            TranslationEngine = scope.TranslationEngine,
            GameVersion = GetGameVersion() ?? string.Empty,
            SourceContentHash = ComputeSourceContentHash(originalTextsAsText),
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow,
        };
    }

    /// <summary>
    ///     Projects one ordered dedicated Tooltip payload onto the current
    ///     text-node keys.
    /// </summary>
    /// <param name="originalPayload">The visible original-facing payload.</param>
    /// <param name="translatedTextsAsText">The stored ordered translations.</param>
    /// <param name="translatedPayload">Receives the projected payload.</param>
    /// <returns>
    ///     <see langword="true" /> when the stored ordered payload matches the
    ///     visible text-node shape; otherwise <see langword="false" />.
    /// </returns>
    private IReadOnlyList<DbFirstPayloadRecoveryCandidate> BuildRecoveryCandidates(
        SourceClientLanguage sourceLanguage,
        DbFirstGameWindowPayload livePayload)
    {
        var scope = new TranslationReuseScope(
            sourceLanguage.PersistenceCode,
            RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(
                this.HandlerConfig.Lang),
            this.GetOperationTranslationEngineId(),
            this.HandlerConfig.TranslateAlreadyTranslatedTexts);
        var probe = this.CreateTooltipText(
            scope,
            livePayload,
            translatedPayload: null);
        var rows = this.findTooltipTextCandidates(probe);
        if (rows.Count == 0)
        {
            return [];
        }

        var candidates = new List<DbFirstPayloadRecoveryCandidate>();
        foreach (var row in rows)
        {
            if (!TryProjectStoredPayload(
                    livePayload,
                    row.OriginalTextsAsText,
                    out var originalCandidatePayload) ||
                !TryProjectStoredPayload(
                    livePayload,
                    row.TranslatedTextsAsText,
                    out var translatedCandidatePayload))
            {
                continue;
            }

            if (!TooltipPayloadRecoveryHelper.HasSemanticallyDistinctPayloads(
                    originalCandidatePayload,
                    translatedCandidatePayload))
            {
                continue;
            }

            candidates.Add(
                new DbFirstPayloadRecoveryCandidate(
                    originalCandidatePayload,
                    translatedCandidatePayload));
        }

        return candidates;
    }

    /// <summary>
    ///     Projects one ordered dedicated Tooltip payload onto the current
    ///     text-node keys.
    /// </summary>
    /// <param name="referencePayload">The visible payload shape to project to.</param>
    /// <param name="storedTextsAsText">The stored ordered payload values.</param>
    /// <param name="projectedPayload">Receives the projected payload.</param>
    /// <returns>
    ///     <see langword="true" /> when the stored ordered payload matches the
    ///     visible text-node shape; otherwise <see langword="false" />.
    /// </returns>
    private static bool TryProjectStoredPayload(
        DbFirstGameWindowPayload referencePayload,
        string? storedTextsAsText,
        out DbFirstGameWindowPayload projectedPayload)
    {
        projectedPayload = DbFirstGameWindowPayload.Empty;

        try
        {
            var storedTexts = JsonConvert.DeserializeObject<List<string>>(
                storedTextsAsText ?? string.Empty);
            if (storedTexts == null ||
                storedTexts.Count != referencePayload.TextNodes.Count ||
                storedTexts.Any(string.IsNullOrWhiteSpace))
            {
                return false;
            }

            var projectedTextNodes = new SortedDictionary<string, string>(
                StringComparer.Ordinal);
            using var originalKeys = GetOrderedTextNodes(
                    referencePayload.TextNodes)
                .Select(pair => pair.Key)
                .GetEnumerator();
            using var storedValues = storedTexts.GetEnumerator();
            while (originalKeys.MoveNext() && storedValues.MoveNext())
            {
                var normalized = TooltipTextNormalizationHelper.NormalizeForCapture(storedValues.Current);
                if (!TooltipSemanticLineHelper.TryProjectFateStatus(
                        referencePayload.TextNodes[originalKeys.Current],
                        normalized,
                        out var projectedText))
                {
                    return false;
                }

                projectedTextNodes[originalKeys.Current] = projectedText;
            }

            projectedPayload = new DbFirstGameWindowPayload(
                [],
                [],
                projectedTextNodes);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Restores cached native layout snapshots so one reused Tooltip addon
    ///     does not accumulate plugin-owned state across distinct payloads.
    /// </summary>
    /// <param name="addon">The live addon.</param>
    /// <param name="restoreLayout">
    ///     Whether dimensions and positions should be restored. When the game
    ///     already repainted a fresh payload, only plugin-added reflow flags are
    ///     released.
    /// </param>
    /// <param name="requireAppliedText">Whether a freshly repainted node may only release plugin flags.</param>
    private void RestoreAppliedLayoutSnapshots(
        AtkUnitBase* addon,
        bool restoreLayout = true,
        bool requireAppliedText = false)
    {
        if (this.appliedLayoutSnapshots.Count == 0)
        {
            return;
        }

        var ordinalsByNodeId = new Dictionary<uint, int>();
        foreach (var nodeAddress in this.ResolveTextNodeAddresses(addon))
        {
            var textNode = (AtkTextNode*)nodeAddress;
            if (textNode == null ||
                !this.IsEffectivelyVisible((AtkResNode*)textNode))
            {
                continue;
            }

            var textNodeKey = DbFirstTextNodeKeyAllocator.ConsumeVisibleNode(
                ordinalsByNodeId,
                textNode->AtkResNode.NodeId);
            if (!this.appliedLayoutSnapshots.TryGetValue(textNodeKey, out var applied) ||
                applied.Layout.TextNodeAddress != nodeAddress)
            {
                continue;
            }

            if (restoreLayout &&
                (!requireAppliedText || !ShouldApplyNativeTextReplacement(this.ReadTextNode(textNode), applied.Text)))
            {
                NativeTextNodeLayoutHelper.RestoreLayoutSnapshot(
                    applied.Layout,
                    string.Empty,
                    restoreText: false,
                    restorePositions: false);
            }
            else
            {
                NativeTextNodeLayoutHelper.ReleaseTextReflowFlags(
                    applied.Layout);
            }
        }

        this.appliedLayoutSnapshots.Clear();
    }

    /// <summary>
    ///     Clears Tooltip addon anchored overlay state and restores native
    ///     visibility when this handler hid the native tooltip.
    /// </summary>
    /// <param name="addon">The live Tooltip addon, if available.</param>
    private void ClearAnchoredOverlay(
        AtkUnitBase* addon,
        string reason = "unspecified")
    {
        OverlayPublicationDiagnostics.Log(
            "TooltipAddonOverlayDiag",
            "handler-clear",
            reason,
            string.Create(
                CultureInfo.InvariantCulture,
                $"{reason}|{this.tooltipAddonOverlay.Display}|{this.nativeTooltipHiddenByOverlay}|" +
                $"{OverlayPublicationDiagnostics.BuildPreview(this.tooltipAddonOverlay.CurrentText)}"),
            string.Create(
                CultureInfo.InvariantCulture,
                $"reason={reason} overlayDisplay={this.tooltipAddonOverlay.Display} " +
                $"nativeTooltipHiddenByOverlay={this.nativeTooltipHiddenByOverlay} addonAvailable={addon != null} " +
                $"textLen={this.tooltipAddonOverlay.CurrentText.Length} " +
                $"preview='{OverlayPublicationDiagnostics.BuildPreview(this.tooltipAddonOverlay.CurrentText)}'"));
        this.tooltipAddonAnchoredOverlayRuntime.Clear(this.tooltipAddonOverlay);
        if (addon != null && this.nativeTooltipHiddenByOverlay)
        {
            addon->IsVisible = true;
        }

        this.nativeTooltipHiddenByOverlay = false;
    }

    /// <summary>
    ///     Builds the current Tooltip addon anchor frame for the dedicated
    ///     anchored overlay runtime.
    /// </summary>
    /// <param name="addon">The live Tooltip addon.</param>
    /// <param name="frame">Receives the resolved anchor frame.</param>
    /// <returns>
    ///     <see langword="true" /> when the Tooltip root bounds were
    ///     available; otherwise <see langword="false" />.
    /// </returns>
    private bool TryBuildTooltipAddonOverlayFrame(
        AtkUnitBase* addon,
        out TooltipAddonOverlayFrame frame)
    {
        frame = default;
        var rootNode = addon == null
            ? null
            : (addon->RootNode != null
                ? addon->RootNode
                : addon->UldManager.RootNode);
        if (addon == null || rootNode == null)
        {
            OverlayPublicationDiagnostics.Log(
                "TooltipAddonOverlayDiag",
                "frame-build-failed",
                addon == null ? "addon-null" : "root-null",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{(addon == null ? "addon-null" : "root-null")}|" +
                    $"{addon != null && addon->RootNode != null}|" +
                    $"{addon != null && addon->UldManager.RootNode != null}"),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"reason={(addon == null ? "addon-null" : "root-null")} " +
                    $"directRootAvailable={addon != null && addon->RootNode != null} " +
                    $"uldRootAvailable={addon != null && addon->UldManager.RootNode != null}"));
            return false;
        }

        if (!rootNode->IsVisible())
        {
            OverlayPublicationDiagnostics.Log(
                "TooltipAddonOverlayDiag",
                "frame-build-failed",
                "root-invisible",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{rootNode->ScreenX}|{rootNode->ScreenY}|{rootNode->Width}|{rootNode->Height}|{addon->IsVisible}"),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"reason=root-invisible addonVisible={addon->IsVisible} " +
                    $"rootPos=({rootNode->ScreenX:0.0},{rootNode->ScreenY:0.0}) rootSize=({rootNode->Width:0.0},{rootNode->Height:0.0})"));
            return false;
        }

        var nativeScale = addon->Scale > 0f ? addon->Scale : 1f;
        frame = new TooltipAddonOverlayFrame(
            new Vector2(rootNode->ScreenX, rootNode->ScreenY),
            new Vector2(
                Math.Max(1f, rootNode->Width * nativeScale),
                Math.Max(1f, rootNode->Height * nativeScale)),
            nativeScale,
            addon->IsVisible);
        OverlayPublicationDiagnostics.Log(
            "TooltipAddonOverlayDiag",
            "frame-built",
            $"{MathF.Round(frame.Position.X / 16f)},{MathF.Round(frame.Position.Y / 16f)}",
            string.Create(
                CultureInfo.InvariantCulture,
                $"{OverlayPublicationDiagnostics.RoundVector(frame.Position).X:0},{OverlayPublicationDiagnostics.RoundVector(frame.Position).Y:0}|" +
                $"{OverlayPublicationDiagnostics.RoundVector(frame.Size).X:0},{OverlayPublicationDiagnostics.RoundVector(frame.Size).Y:0}|" +
                $"{frame.NativeScale:0.##}|{frame.NativeVisible}"),
            string.Create(
                CultureInfo.InvariantCulture,
                $"framePos={OverlayPublicationDiagnostics.FormatVector(frame.Position)} " +
                $"frameSize={OverlayPublicationDiagnostics.FormatVector(frame.Size)} " +
                $"nativeScale={frame.NativeScale:0.##} nativeVisible={frame.NativeVisible}"));
        return true;
    }

    /// <summary>
    ///     Builds one newline-delimited tooltip overlay body from the ordered
    ///     text-node payload.
    /// </summary>
    /// <param name="payload">The ordered payload.</param>
    /// <returns>The overlay body text.</returns>
    private static string BuildTooltipOverlayBody(
        DbFirstGameWindowPayload payload)
    {
        return string.Join(
            "\n",
            GetOrderedTextNodes(payload.TextNodes)
                .Select(static pair => pair.Value));
    }

    /// <summary>
    ///     Resolves the live Tooltip addon even when this handler previously
    ///     hid it for anchored overlay presentation.
    /// </summary>
    /// <returns>The live Tooltip addon instance, if any.</returns>
    private static AtkUnitBase* ResolveTooltipAddonInstance()
    {
        var atkStage = AtkStage.Instance();
        return atkStage == null
            ? null
            : atkStage->RaptureAtkUnitManager->GetAddonByName("Tooltip");
    }

    /// <summary>
    ///     Orders visible text-node payload entries by their numeric node id
    ///     and duplicate visible-node ordinal.
    /// </summary>
    /// <param name="textNodes">The text-node payload to order.</param>
    /// <returns>The entries in their stable numeric node-key order.</returns>
    private static IEnumerable<KeyValuePair<string, string>> GetOrderedTextNodes(
        SortedDictionary<string, string> textNodes)
    {
        return textNodes
            .OrderBy(pair => GetTextNodeKeyOrder(pair.Key).NodeId)
            .ThenBy(pair => GetTextNodeKeyOrder(pair.Key).Ordinal)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal);
    }

    /// <summary>
    ///     Parses one text-node payload key into numeric order parts.
    /// </summary>
    /// <param name="key">The text-node key.</param>
    /// <returns>The parsed node id and duplicate ordinal.</returns>
    private static (uint NodeId, int Ordinal) GetTextNodeKeyOrder(string key)
    {
        var separators = key.Split(':', 2);
        return separators.Length == 2 &&
               uint.TryParse(separators[0], out var nodeId) &&
               int.TryParse(separators[1], out var ordinal)
            ? (nodeId, ordinal)
            : (uint.MaxValue, int.MaxValue);
    }

    /// <summary>
    ///     Computes the stable hash used to key one ordered Tooltip original
    ///     payload.
    /// </summary>
    /// <param name="originalTextsAsText">The normalized ordered source JSON.</param>
    /// <returns>The uppercase SHA-256 hash.</returns>
    private static string ComputeSourceContentHash(string originalTextsAsText)
    {
        var bytes = SHA256.HashData(
            Encoding.UTF8.GetBytes(originalTextsAsText));
        return Convert.ToHexString(bytes);
    }
}

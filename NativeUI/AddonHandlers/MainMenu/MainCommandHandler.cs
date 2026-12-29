// <copyright file="MainCommandHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.Helpers;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;
using ValueType = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType;

namespace Echoglossian.NativeUI.AddonHandlers.MainMenu;

/// <summary>
///     Handles DB-first translation for the main command menu.
/// </summary>
public unsafe class MainCommandHandler : DbFirstGameWindowAddonHandler
{
    private const int FirstMainCommandButtonNodeId = 2;
    private const int LastMainCommandButtonNodeId = 8;

    private readonly Config config;
    private readonly Dictionary<int, (NativeTextMutation Text, FormattedLabel? Rich)> hoverRefreshMutations = [];
    private nint hoverRefreshOwner;
    private bool restoringNativeHover;
    private long observedCategoryCacheRevision = -1;

    /// <summary>
    ///     Initializes a new instance of the
    ///     <see cref="MainCommandHandler" /> class.
    /// </summary>
    /// <param name="config">The configuration settings for the plugin.</param>
    /// <param name="hoverTooltipManager">The shared hover-tooltip manager.</param>
    /// <param name="translationService">The service used for translating text.</param>
    public MainCommandHandler(
        Config config,
        HoverTooltipManager hoverTooltipManager,
        TranslationService translationService)
        : base(
            addonName: "_MainCommand",
            config: config,
            hoverTooltipManager: hoverTooltipManager,
            translationService: translationService,
            enabledSelector: static configuration =>
                configuration.TranslateGameMainMenu,
            useAtkValues: true,
            useTextNodes: false,
            displayModeSelector: static configuration =>
                configuration.GameMainMenuWindowTranslationDisplayMode)
    {
        this.config = config;
    }

    /// <inheritdoc />
    protected override bool ShouldReuseCompatiblePayloads()
    {
        return false;
    }

    /// <inheritdoc />
    private protected override bool ShouldPreferSupplementalPayload(
        DbFirstGameWindowPayload payload)
    {
        return MainCommandCanonicalTextResolver.IsCanonicalCategoryPayload(
            payload.AtkValues);
    }

    /// <inheritdoc />
    private protected override bool ShouldPersistNewGameWindowPayload(
        SourceClientLanguage sourceLanguage,
        DbFirstGameWindowPayload originalPayload,
        DbFirstGameWindowPayload translatedPayload)
    {
        return !MainCommandCanonicalTextResolver.IsCanonicalCategoryPayload(
            originalPayload.AtkValues);
    }

    /// <inheritdoc />
    private protected override bool ShouldQueueNewGameWindowTranslation(
        TranslationReuseScope scope,
        DbFirstSourceOperation sourceOperation,
        SourceClientLanguage sourceLanguage,
        DbFirstGameWindowPayload originalPayload,
        bool retryCoolingDown)
    {
        return !MainCommandCanonicalTextResolver.IsCanonicalCategoryPayload(
            originalPayload.AtkValues);
    }

    /// <inheritdoc />
    protected override void OnLifecycleEvent(AddonEvent evt, AddonArgs args)
    {
        if (this.restoringNativeHover)
        {
            return;
        }

        if (evt == AddonEvent.PreRefresh && this.config.Translate && this.config.TranslateGameMainMenu)
        {
            this.TryApplyHoverRefreshTranslation(args);
        }

        base.OnLifecycleEvent(evt, args);
    }

    /// <inheritdoc />
    public override void OnPluginUnload()
    {
        base.OnPluginUnload();
        if (this.hoverRefreshOwner != nint.Zero)
        {
            this.RestoreNativeHoverLabels(GameGuiInterface.GetAddonByName<AtkUnitBase>("_MainCommand"));
            this.ClearHoverRefreshMutations();
        }
    }

    /// <inheritdoc />
    protected override void OnCleanupEvent(AddonEvent evt, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if ((nint)addon == this.hoverRefreshOwner && evt == AddonEvent.PreFinalize)
        {
            this.ClearHoverRefreshMutations();
        }

        base.OnCleanupEvent(evt, args);
        if (evt == AddonEvent.PreHide)
        {
            this.RestoreNativeHoverLabels(addon);
        }
    }

    /// <summary>Rebuilds game-owned hover labels from the restored live payload.</summary>
    /// <param name="addon">The current main command addon.</param>
    private void RestoreNativeHoverLabels(AtkUnitBase* addon)
    {
        if (addon == null || this.hoverRefreshOwner != (nint)addon ||
            this.hoverRefreshMutations.Count == 0)
        {
            return;
        }

        if (!addon->IsReady || addon->AtkValues == null)
        {
            this.ClearHoverRefreshMutations();
            return;
        }

        var needsRefresh = false;
        foreach (var (index, mutation) in this.hoverRefreshMutations)
        {
            if ((uint)index >= addon->AtkValuesCount ||
                !TryReadHoverText(in addon->AtkValues[index], out var liveText))
            {
                continue;
            }

            if (mutation.Rich != null)
            {
                needsRefresh |= mutation.Rich.Restore(ref addon->AtkValues[index]);
            }
            else if (mutation.Text.Owns(liveText))
            {
                addon->AtkValues[index].SetManagedString(mutation.Text.OriginalText);
                needsRefresh = true;
            }
            else if (string.Equals(liveText, mutation.Text.OriginalText, StringComparison.Ordinal))
            {
                // Refresh arguments can be separate from the live payload.
                needsRefresh = true;
            }
        }

        this.ClearHoverRefreshMutations();
        if (!needsRefresh)
        {
            return;
        }

        this.restoringNativeHover = true;
        try
        {
            var stage = AtkStage.Instance();
            if (stage != null && stage->TooltipManager.ParentAddonId == addon->Id &&
                stage->TooltipManager.TooltipType == (byte)AtkTooltipType.Text)
            {
                stage->TooltipManager.HideTooltip(addon->Id);
            }

            addon->OnRefresh(addon->AtkValuesCount, addon->AtkValues);
        }
        finally
        {
            this.restoringNativeHover = false;
        }
    }

    /// <summary>Discards refresh mutations owned by the previous addon state.</summary>
    private void ClearHoverRefreshMutations()
    {
        this.hoverRefreshMutations.Clear();
        this.hoverRefreshOwner = nint.Zero;
    }

    /// <inheritdoc />
    protected override void OnPreDrawEvent(AddonEvent evt, AddonArgs args)
    {
        var categoryCacheRevision =
            ReferenceTextCacheRegistry.MainCommandCategoryTexts.Revision;
        if (categoryCacheRevision != this.observedCategoryCacheRevision)
        {
            this.observedCategoryCacheRevision = categoryCacheRevision;
            this.RequestPreDrawRefresh();
        }

        base.OnPreDrawEvent(evt, args);
    }

    /// <inheritdoc />
    protected override bool ShouldCaptureAtkValue(
        int index,
        in AtkValue value,
        string visibleText)
    {
        return index >=
                   MainCommandCanonicalTextResolver.FirstCategoryPayloadIndex &&
               index <=
                   MainCommandCanonicalTextResolver.LastCategoryPayloadIndex;
    }

    /// <inheritdoc />
    private protected override bool TryResolveSupplementalTranslatedPayload(
        SourceClientLanguage sourceLanguage,
        DbFirstGameWindowPayload originalPayload,
        out DbFirstGameWindowPayload translatedPayload)
    {
        translatedPayload = DbFirstGameWindowPayload.Empty;
        var scope = new TranslationReuseScope(
            sourceLanguage.PersistenceCode,
            RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(
                this.config.Lang),
            this.GetOperationTranslationEngineId(),
            this.config.TranslateAlreadyTranslatedTexts);

        if (!MainCommandCanonicalTextResolver
                .TryResolveTranslatedCategoryIntMap(
                originalPayload.AtkValues,
                scope,
                GetGameVersion(),
                out var translatedAtkValues,
                out var formattedAtkValues))
        {
            return false;
        }

        translatedPayload = new DbFirstGameWindowPayload(
            translatedAtkValues,
            [],
            new SortedDictionary<string, string>(StringComparer.Ordinal))
        {
            FormattedAtkValues = formattedAtkValues,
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
        var scope = new TranslationReuseScope(
            sourceLanguage.PersistenceCode,
            RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(
                this.config.Lang),
            this.GetOperationTranslationEngineId(),
            this.config.TranslateAlreadyTranslatedTexts);

        if (!MainCommandCanonicalTextResolver
                .TryResolveOriginalCategoryIntMap(
                livePayload.AtkValues,
                scope,
                GetGameVersion(),
                out var originalAtkValues))
        {
            return false;
        }

        originalPayload = new DbFirstGameWindowPayload(
            originalAtkValues,
            [],
            new SortedDictionary<string, string>(StringComparer.Ordinal));
        return true;
    }

    /// <inheritdoc />
    private protected override bool TryRegisterCustomHoverTooltips(
        AtkUnitBase* addon,
        DbFirstGameWindowPayload originalPayload,
        DbFirstGameWindowPayload translatedPayload,
        JournalTranslationDisplayMode displayMode)
    {
        var buttonNodes = CollectMainCommandButtonNodes(addon);
        if (buttonNodes.Count == 0)
        {
            return false;
        }

        var payloadCount = Math.Min(
            buttonNodes.Count,
            LastMainCommandButtonNodeId - FirstMainCommandButtonNodeId + 1);
        var registeredAny = false;

        for (var offset = 0; offset < payloadCount; offset++)
        {
            var payloadIndex =
                MainCommandCanonicalTextResolver.FirstCategoryPayloadIndex +
                offset;
            if (!originalPayload.AtkValues.TryGetValue(
                    payloadIndex,
                    out var originalText) ||
                !translatedPayload.AtkValues.TryGetValue(
                    payloadIndex,
                    out var translatedText))
            {
                continue;
            }

            var node = (AtkResNode*)buttonNodes[offset];
            var left = node->ScreenX - 8f;
            var top = node->ScreenY - 4f;
            var right = node->ScreenX + Math.Max(1f, node->Width) + 8f;
            var bottom = node->ScreenY + Math.Max(1f, node->Height) + 4f;

            this.RegisterTranslatedHoverTooltip(
                $"button-{payloadIndex}",
                new Vector2(left, top),
                new Vector2(right, bottom),
                originalText,
                translatedText,
                displayMode,
                translatedPayload.FormattedAtkValues?.TryGetValue(payloadIndex, out var label) == true
                    ? label
                    : (ReadOnlySeString?)null);
            registeredAny = true;
        }

        return registeredAny;
    }

    /// <summary>
    ///     Collects the visible main-command button components in left-to-right
    ///     order.
    /// </summary>
    /// <param name="addon">The live main-command addon.</param>
    /// <returns>The visible command button nodes.</returns>
    private static List<nint> CollectMainCommandButtonNodes(
        AtkUnitBase* addon)
    {
        var nodes = new List<nint>();
        if (addon == null ||
            addon->UldManager.NodeList == null ||
            addon->UldManager.NodeListCount <= 0)
        {
            return nodes;
        }

        for (var index = 0; index < addon->UldManager.NodeListCount; index++)
        {
            var node = addon->UldManager.NodeList[index];
            if (node == null ||
                !node->IsVisible() ||
                node->NodeId < FirstMainCommandButtonNodeId ||
                node->NodeId > LastMainCommandButtonNodeId ||
                (ushort)node->Type < 1000)
            {
                continue;
            }

            nodes.Add((nint)node);
        }

        nodes.Sort(
            static (left, right) =>
                ((AtkResNode*)left)->ScreenX.CompareTo(((AtkResNode*)right)->ScreenX));
        return nodes;
    }

    /// <summary>
    ///     Applies translated hover labels directly to the refresh payload when
    ///     the main command menu reprocesses its <c>AtkValue</c>s.
    /// </summary>
    /// <param name="args">The lifecycle arguments for the refresh event.</param>
    private void TryApplyHoverRefreshTranslation(AddonArgs args)
    {
        if (args.AddonName != "_MainCommand" ||
            args is not AddonRefreshArgs refreshArgs ||
            args.Addon.Address == IntPtr.Zero ||
            refreshArgs.AtkValues == IntPtr.Zero ||
            refreshArgs.AtkValueCount <=
                MainCommandCanonicalTextResolver.FirstCategoryPayloadIndex)
        {
            return;
        }

        var atkValues = (AtkValue*)refreshArgs.AtkValues;
        if (atkValues == null)
        {
            return;
        }

        var livePayload = CaptureRefreshPayload(
            atkValues,
            refreshArgs.AtkValueCount);
        if (livePayload.IsEmpty)
        {
            return;
        }

        if (!RuntimeLanguageHelper.TryResolveCurrentSourceLanguage(
                out var sourceLanguage))
        {
            return;
        }

        var originalPayload = livePayload;
        if (this.TryResolveSupplementalOriginalPayload(
                sourceLanguage,
                livePayload,
                out var canonicalOriginalPayload))
        {
            originalPayload = canonicalOriginalPayload;
        }

        var isCanonicalCategoryPayload =
            MainCommandCanonicalTextResolver.IsCanonicalCategoryPayload(
                originalPayload.AtkValues);
        var resolved = isCanonicalCategoryPayload
            ? this.TryResolveSupplementalTranslatedPayload(
                sourceLanguage,
                originalPayload,
                out var translatedPayload)
            : this.TryResolveExactPersistedGameWindowPayload(
                sourceLanguage,
                originalPayload,
                out translatedPayload);
        if (!resolved)
        {
            return;
        }

        var displayMode = TranslationDisplayModeHelper.GetEffectiveDisplayMode(
            this.config.GameMainMenuWindowTranslationDisplayMode,
            this.config.OverlayOnlyLanguage);
        translatedPayload = this.NormalizeTranslatedPayloadForDisplayMode(
            translatedPayload,
            displayMode);

        if (TranslationDisplayModeHelper.WritesNativeTranslation(displayMode))
        {
            this.ApplyTranslatedRefreshPayload(
                args.Addon.Address,
                atkValues,
                refreshArgs.AtkValueCount,
                originalPayload,
                translatedPayload);
        }

        if (!TranslationDisplayModeHelper.UsesHoverTooltips(displayMode))
        {
            return;
        }

        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null || !addon->IsVisible)
        {
            return;
        }

        this.TryRegisterCustomHoverTooltips(
            addon,
            originalPayload,
            translatedPayload,
            displayMode);
    }

    /// <summary>
    ///     Normalizes one translated main-command payload only when the active
    ///     display mode will write the text into the native UI.
    /// </summary>
    /// <param name="translatedPayload">The translated payload to normalize.</param>
    /// <param name="displayMode">The active display mode.</param>
    /// <returns>The payload to use for refresh apply and hover state.</returns>
    private DbFirstGameWindowPayload NormalizeTranslatedPayloadForDisplayMode(
        DbFirstGameWindowPayload translatedPayload,
        JournalTranslationDisplayMode displayMode)
    {
        if (!TranslationDisplayModeHelper.WritesNativeTranslation(displayMode))
        {
            return translatedPayload;
        }

        var normalizeText =
            Echoglossian.TryCreateNativeReplacementTextNormalizer(this.config);
        if (normalizeText == null)
        {
            return translatedPayload;
        }

        return NativeReplacementTextNormalizationHelper.NormalizePayload(
            translatedPayload,
            normalizeText);
    }

    /// <summary>
    ///     Captures the hover-label portion of the main command refresh payload.
    /// </summary>
    /// <param name="atkValues">The refresh ATK value buffer.</param>
    /// <param name="atkValueCount">The number of values in the buffer.</param>
    /// <returns>The captured DB-first payload.</returns>
    private static DbFirstGameWindowPayload CaptureRefreshPayload(
        AtkValue* atkValues,
        uint atkValueCount)
    {
        var capturedAtkValues = new SortedDictionary<int, string>();

        for (var index =
                 MainCommandCanonicalTextResolver.FirstCategoryPayloadIndex;
             index <=
                 MainCommandCanonicalTextResolver.LastCategoryPayloadIndex &&
             index < atkValueCount;
             index++)
        {
            ref var value = ref atkValues[index];
            if (!TryReadHoverText(in value, out var text) || string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            capturedAtkValues[(int)index] = text;
        }

        return new DbFirstGameWindowPayload(
            capturedAtkValues,
            new SortedDictionary<int, string>(),
            new SortedDictionary<string, string>(StringComparer.Ordinal));
    }

    /// <summary>
    ///     Writes translated hover labels into the refresh ATK value buffer.
    /// </summary>
    /// <param name="addonAddress">The instance consuming the refresh payload.</param>
    /// <param name="atkValues">The refresh ATK value buffer.</param>
    /// <param name="atkValueCount">The number of values in the buffer.</param>
    /// <param name="originalPayload">Canonical originals from this refresh for checking native labels.</param>
    /// <param name="translatedPayload">The translated payload to apply.</param>
    internal void ApplyTranslatedRefreshPayload(
        nint addonAddress,
        AtkValue* atkValues,
        uint atkValueCount,
        DbFirstGameWindowPayload originalPayload,
        DbFirstGameWindowPayload translatedPayload)
    {
        if (this.hoverRefreshOwner != addonAddress)
        {
            this.ClearHoverRefreshMutations();
        }

        foreach (var (index, translatedText) in translatedPayload.AtkValues)
        {
            if (index <
                    MainCommandCanonicalTextResolver.FirstCategoryPayloadIndex ||
                index >
                    MainCommandCanonicalTextResolver.LastCategoryPayloadIndex ||
                index >= atkValueCount)
            {
                continue;
            }

            ref var value = ref atkValues[index];
            if (!TryReadHoverText(in value, out var liveText))
            {
                continue;
            }

            if (this.TryApplyFormattedAtkValue(addonAddress, index, ref value, originalPayload, translatedPayload))
            {
                continue;
            }

            var previousMutation = this.hoverRefreshMutations.GetValueOrDefault(index).Text;
            if (string.Equals(liveText, translatedText, StringComparison.Ordinal))
            {
                // The common handler can write the live value before the game consumes it in OnRefresh.
                if (!previousMutation.Owns(liveText) && this.CurrentRuntimeState is { } state &&
                    state.TranslatedPayload.AtkValues.TryGetValue(index, out var applied) &&
                    string.Equals(applied, liveText, StringComparison.Ordinal) &&
                    state.OriginalPayload.AtkValues.TryGetValue(index, out var original) &&
                    !string.Equals(original, liveText, StringComparison.Ordinal))
                {
                    this.hoverRefreshOwner = addonAddress;
                    this.hoverRefreshMutations[index] = (new NativeTextMutation(original, applied), null);
                }

                continue;
            }

            this.hoverRefreshOwner = addonAddress;
            this.hoverRefreshMutations[index] = (previousMutation.WithReplacement(liveText, translatedText), null);
            value.SetManagedString(translatedText);
        }
    }

    /// <inheritdoc />
    private protected override void ApplyFormattedAtkValue(
        nint owner, int index, ref AtkValue value, string source, ReadOnlySeString target)
    {
        if (this.hoverRefreshOwner != owner)
        {
            this.ClearHoverRefreshMutations();
        }

        var label = this.hoverRefreshMutations.GetValueOrDefault(index).Rich ??
            FormattedLabel.Capture(in value, source, target);
        if (label != null && label.Apply(ref value))
        {
            this.hoverRefreshOwner = owner;
            this.hoverRefreshMutations[index] = (default, label);
        }
    }

    /// <inheritdoc />
    private protected override void RestoreFormattedAtkValue(nint owner, int index, ref AtkValue value)
    {
        if (this.hoverRefreshOwner == owner && this.hoverRefreshMutations.GetValueOrDefault(index).Rich is { } label)
        {
            label.Restore(ref value);
        }
    }

    /// <summary>Tracks one category label across the live ATK value and the game's separate refresh buffer.</summary>
    private sealed class FormattedLabel
    {
        private readonly ReadOnlySeString original;
        private readonly ReadOnlySeString target;

        /// <summary>Copies the live source before the first managed string assignment.</summary>
        private FormattedLabel(ReadOnlySeString original, ReadOnlySeString target)
        {
            this.original = original;
            this.target = target;
        }

        /// <summary>Requires a matching current category before claiming the slot.</summary>
        internal static FormattedLabel? Capture(in AtkValue value, string source, ReadOnlySeString target)
        {
            if (!value.String.HasValue)
            {
                return null;
            }

            var live = value.String.AsSpan();
            if (live.IsEmpty || live.Length > 4096 || live.SequenceEqual(target.Data.Span))
            {
                return null;
            }

            var original = new ReadOnlySeString(live);
            return original.ExtractText() == source ? new FormattedLabel(original, target) : null;
        }

        /// <summary>Only rewrites the original, including after a game refresh.</summary>
        internal bool Apply(ref AtkValue value)
        {
            if (!value.String.HasValue || !value.String.AsSpan().SequenceEqual(this.original.Data.Span))
            {
                return false;
            }

            Write(ref value, this.target);
            return true;
        }

        /// <summary>Rebuilds native hover labels only for our own bytes or an already restored original.</summary>
        internal bool Restore(ref AtkValue value)
        {
            if (!value.String.HasValue)
            {
                return false;
            }

            if (value.String.AsSpan().SequenceEqual(this.target.Data.Span))
            {
                Write(ref value, this.original);
                return true;
            }

            return value.String.AsSpan().SequenceEqual(this.original.Data.Span);
        }

        /// <summary>Supplies a terminated span to the copy-owning ATK setter.</summary>
        private static void Write(ref AtkValue value, ReadOnlySeString text)
        {
            var builder = Lumina.Text.SeStringBuilder.SharedPool.Get();
            try
            {
                value.SetManagedString(builder.Append(text).GetViewAsSpan());
            }
            finally
            {
                Lumina.Text.SeStringBuilder.SharedPool.Return(builder);
            }
        }
    }

    /// <summary>Reads one initialized native hover label.</summary>
    /// <param name="value">The live callback or addon value.</param>
    /// <param name="text">The decoded text when the value holds a string.</param>
    /// <returns>True when a string can be read.</returns>
    private static bool TryReadHoverText(in AtkValue value, out string text)
    {
        text = string.Empty;
        if (value.Type is not (ValueType.String or ValueType.ConstString or ValueType.ManagedString) ||
            !value.String.HasValue)
        {
            return false;
        }

        text = MemoryHelper.ReadSeStringAsString(out _, (nint)value.String.Value);
        return true;
    }
}

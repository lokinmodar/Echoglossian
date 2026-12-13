// <copyright file="QuestAddonHandlerDependencies.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.AddonHandlers.Quest;

/// <summary>
///     Delegate used to read a queued quest translation from the shared
///     broker.
/// </summary>
/// <param name="key">Stable translation key.</param>
/// <param name="translatedText">The cached translated text, if any.</param>
/// <returns>True when a cached translation exists.</returns>
internal delegate bool TryGetQueuedTranslationDelegate(
    string key,
    out string translatedText);

/// <summary>
///     Delegate used to queue a quest translation request.
/// </summary>
/// <param name="key">Stable translation key.</param>
/// <param name="resolver">Function that resolves the translated text.</param>
/// <param name="onResolved">Optional callback invoked once the text is cached.</param>
/// <returns>True when the request was queued.</returns>
internal delegate bool QueueTranslationDelegate(
    string key,
    Func<Task<string>> resolver,
    Action<string>? onResolved = null);

/// <summary>
///     Delegate used to queue a quest translation batch request.
/// </summary>
/// <param name="key">Stable translation key.</param>
/// <param name="sourceTexts">The source texts that will be translated.</param>
/// <param name="sourceLanguage">The captured source client language.</param>
/// <param name="onResolved">Optional callback invoked with the translated batch.</param>
/// <returns>True when the request was queued.</returns>
internal delegate bool QueueTranslationBatchDelegate(
    string key,
    IReadOnlyCollection<string> sourceTexts,
    SourceClientLanguage sourceLanguage,
    Action<string[]>? onResolved = null);

/// <summary>
///     Delegate used to request background prefetch for an accepted quest.
/// </summary>
/// <param name="questId">The accepted quest identifier to prefetch.</param>
/// <param name="source">
///     The quest surface requesting the prioritized prefetch.
/// </param>
internal delegate void RequestAcceptedQuestPrefetchDelegate(
    uint questId,
    string? source = null);

/// <summary>
///     Delegate used to remove quest hover tooltips by prefix.
/// </summary>
/// <param name="prefix">The tooltip key prefix to remove.</param>
internal delegate void RemoveHoverTooltipByPrefixDelegate(string prefix);

/// <summary>
///     Delegate used to register a hover tooltip against a live addon window.
/// </summary>
/// <param name="key">Stable key used to refresh the tooltip target.</param>
/// <param name="addon">The live addon window to anchor the tooltip to.</param>
/// <param name="originalText">The original visible text.</param>
/// <param name="translatedText">The translated text.</param>
/// <param name="translatedPayloadReady">
/// Whether the tooltip payload required by the current mode is ready.
/// </param>
/// <param name="swapEnabled">Optional explicit swap override.</param>
/// <param name="forceEnabled">Whether to register even if tooltips are disabled.</param>
/// <param name="denseHitbox">Whether to use the denser addon hitbox.</param>
internal unsafe delegate void RegisterTranslatedHoverTooltipAddonDelegate(
    string key,
    AtkUnitBase* addon,
    string originalText,
    string translatedText,
    bool translatedPayloadReady = true,
    bool? swapEnabled = null,
    bool forceEnabled = false,
    bool denseHitbox = false);

/// <summary>
///     Delegate used to register a hover tooltip against a live text node.
/// </summary>
/// <param name="key">Stable key used to refresh the tooltip target.</param>
/// <param name="textNode">The text node to anchor the tooltip to.</param>
/// <param name="originalText">The original visible text.</param>
/// <param name="translatedText">The translated text.</param>
/// <param name="translatedPayloadReady">
/// Whether the tooltip payload required by the current mode is ready.
/// </param>
/// <param name="swapEnabled">Optional explicit swap override.</param>
/// <param name="forceEnabled">Whether to register even if tooltips are disabled.</param>
/// <param name="denseHitbox">Whether to use the denser node hitbox.</param>
internal unsafe delegate void RegisterTranslatedHoverTooltipTextNodeDelegate(
    string key,
    AtkTextNode* textNode,
    string originalText,
    string translatedText,
    bool translatedPayloadReady = true,
    bool? swapEnabled = null,
    bool forceEnabled = false,
    bool denseHitbox = false);

/// <summary>
///     Delegate used to register a hover tooltip against a live generic node.
/// </summary>
/// <param name="key">Stable key used to refresh the tooltip target.</param>
/// <param name="node">The node to anchor the tooltip to.</param>
/// <param name="originalText">The original visible text.</param>
/// <param name="translatedText">The translated text.</param>
/// <param name="translatedPayloadReady">
/// Whether the tooltip payload required by the current mode is ready.
/// </param>
/// <param name="swapEnabled">Optional explicit swap override.</param>
/// <param name="forceEnabled">Whether to register even if tooltips are disabled.</param>
/// <param name="denseHitbox">Whether to use the denser node hitbox.</param>
internal unsafe delegate void RegisterTranslatedHoverTooltipResNodeDelegate(
    string key,
    AtkResNode* node,
    string originalText,
    string translatedText,
    bool translatedPayloadReady = true,
    bool? swapEnabled = null,
    bool forceEnabled = false,
    bool denseHitbox = false);

/// <summary>
///     Delegate used to register a hover tooltip from explicit screen bounds.
/// </summary>
/// <param name="key">Stable key used to refresh the tooltip target.</param>
/// <param name="topLeft">Top-left screen coordinate.</param>
/// <param name="bottomRight">Bottom-right screen coordinate.</param>
/// <param name="originalText">The original visible text.</param>
/// <param name="translatedText">The translated text.</param>
/// <param name="translatedPayloadReady">
/// Whether the tooltip payload required by the current mode is ready.
/// </param>
/// <param name="swapEnabled">Optional explicit swap override.</param>
/// <param name="forceEnabled">Whether to register even if tooltips are disabled.</param>
internal delegate void RegisterTranslatedHoverTooltipBoundsDelegate(
    string key,
    Vector2 topLeft,
    Vector2 bottomRight,
    string originalText,
    string translatedText,
    bool translatedPayloadReady = true,
    bool? swapEnabled = null,
    bool forceEnabled = false);

/// <summary>
///     Delegate used to register a hover tooltip from explicit screen bounds
///     while preserving rich original capture from a live text node.
/// </summary>
/// <param name="key">Stable key used to refresh the tooltip target.</param>
/// <param name="topLeft">Top-left screen coordinate.</param>
/// <param name="bottomRight">Bottom-right screen coordinate.</param>
/// <param name="textNode">The live text node used for rich original capture.</param>
/// <param name="originalText">The original visible text.</param>
/// <param name="translatedText">The translated text.</param>
/// <param name="translatedPayloadReady">
/// Whether the tooltip payload required by the current mode is ready.
/// </param>
/// <param name="swapEnabled">Optional explicit swap override.</param>
/// <param name="forceEnabled">Whether to register even if tooltips are disabled.</param>
internal unsafe delegate void RegisterTranslatedHoverTooltipTextNodeBoundsDelegate(
    string key,
    Vector2 topLeft,
    Vector2 bottomRight,
    AtkTextNode* textNode,
    string originalText,
    string translatedText,
    bool translatedPayloadReady = true,
    bool? swapEnabled = null,
    bool forceEnabled = false);

/// <summary>
///     Delegate used to log one popup-body hover geometry decision for
///     temporary tooltip-registration diagnostics.
/// </summary>
/// <param name="key">The tooltip key being prepared.</param>
/// <param name="preferredHoverNodeKind">
/// The resolved structural node kind, if any.
/// </param>
/// <param name="preferredTopLeft">
/// The structural node top-left corner, if any.
/// </param>
/// <param name="preferredBottomRight">
/// The structural node bottom-right corner, if any.
/// </param>
/// <param name="explicitBoundsBuilt">
/// Whether explicit popup-body bounds were successfully built.
/// </param>
/// <param name="explicitTopLeft">
/// The explicit bounds top-left corner when one was built.
/// </param>
/// <param name="explicitBottomRight">
/// The explicit bounds bottom-right corner when one was built.
/// </param>
/// <param name="finalAnchorKind">
/// The final anchor kind used for registration.
/// </param>
internal delegate void LogPopupBodyHoverGeometryDecisionDelegate(
    string key,
    string preferredHoverNodeKind,
    Vector2 preferredTopLeft,
    Vector2 preferredBottomRight,
    bool explicitBoundsBuilt,
    Vector2 explicitTopLeft,
    Vector2 explicitBottomRight,
    HoverTooltipAnchorKind finalAnchorKind);

/// <summary>
///     Bundles the quest-specific delegates and services needed by standalone
///     quest handlers.
/// </summary>
internal sealed class QuestAddonHandlerDependencies
{
  /// <summary>Gets or sets the active plugin configuration.</summary>
  public required Config Config { get; init; }

  /// <summary>Gets or sets the shared translation service.</summary>
  public required TranslationService TranslationService { get; init; }

  /// <summary>Gets or sets the full quest lookup delegate.</summary>
  public required Func<QuestPlate, QuestPlate?> FindQuestPlate { get; init; }

  /// <summary>Gets or sets the name-only quest lookup delegate.</summary>
  public required Func<QuestPlate, QuestPlate?> FindQuestPlateByName { get; init; }

  /// <summary>
  ///     Gets or sets the non-blocking cache-first QuestPlate lookup delegate
  ///     used by callback-reachable quest surfaces.
  /// </summary>
  public Func<QuestPlate, SourceClientLanguage, QuestPlate?>
      FindQuestPlateCacheFirst { get; init; } = static (_, _) => null;

  /// <summary>Gets the bounded authoritative lookup for a queued quest operation.</summary>
  public Func<QuestPlate, bool, Task<QuestPlate?>>? FindQuestPlateAsync { get; init; }

  /// <summary>Gets or sets the dedicated popup-text lookup delegate.</summary>
  public required Func<QuestPopupText, QuestPopupText?> FindQuestPopupText { get; init; }

  /// <summary>Gets the bounded authoritative lookup for a queued popup operation.</summary>
  public Func<QuestPopupText, Task<QuestPopupText?>>? FindQuestPopupTextAsync { get; init; }

  /// <summary>Gets or sets the quest insert delegate.</summary>
  public required Func<QuestPlate, Task<string>> InsertQuestPlate { get; init; }

  /// <summary>Gets or sets the popup insert delegate.</summary>
  public required Func<QuestPopupText, Task<string>> InsertQuestPopupTextAsync { get; init; }

  /// <summary>Gets or sets the quest update delegate.</summary>
  public required Func<QuestPlate, Task<string>> UpdateQuestPlate { get; init; }

  /// <summary>Gets or sets the game-version update delegate.</summary>
  public required Action<int, string?> UpdateQuestPlateGameVersion { get; init; }

  /// <summary>Gets or sets the quest text normalization delegate.</summary>
  public required Func<string, string> NormalizeText { get; init; }

    /// <summary>Gets or sets the global translation-state guard.</summary>
    public required Func<bool> DisableTranslationAccordingToState { get; init; }

  /// <summary>Gets or sets the queued translation lookup delegate.</summary>
  public required TryGetQueuedTranslationDelegate TryGetQueuedTranslation { get; init; }

  /// <summary>Gets or sets the queued translation delegate.</summary>
  public required QueueTranslationDelegate QueueTranslation { get; init; }

  /// <summary>Gets or sets the queued batch translation delegate.</summary>
  public required QueueTranslationBatchDelegate QueueTranslationBatch { get; init; }

  /// <summary>Gets or sets the accepted-quest prefetch request delegate.</summary>
  public required RequestAcceptedQuestPrefetchDelegate
      RequestAcceptedQuestPrefetch { get; init; }

  /// <summary>Gets or sets the hover tooltip prefix removal delegate.</summary>
  public required RemoveHoverTooltipByPrefixDelegate RemoveHoverTooltipByPrefix { get; init; }

  /// <summary>Gets or sets the addon tooltip registration delegate.</summary>
  public required RegisterTranslatedHoverTooltipAddonDelegate
      RegisterTranslatedHoverTooltipAddon { get; init; }

  /// <summary>Gets or sets the text-node tooltip registration delegate.</summary>
  public required RegisterTranslatedHoverTooltipTextNodeDelegate
      RegisterTranslatedHoverTooltipTextNode { get; init; }

  /// <summary>Gets or sets the generic-node tooltip registration delegate.</summary>
  public required RegisterTranslatedHoverTooltipResNodeDelegate
      RegisterTranslatedHoverTooltipResNode { get; init; }

  /// <summary>Gets or sets the bounds-based tooltip registration delegate.</summary>
  public required RegisterTranslatedHoverTooltipBoundsDelegate
      RegisterTranslatedHoverTooltipBounds { get; init; }

  /// <summary>
  ///     Gets or sets the bounds-based tooltip registration delegate that
  ///     still captures rich original text from one live text node.
  /// </summary>
  public required RegisterTranslatedHoverTooltipTextNodeBoundsDelegate
      RegisterTranslatedHoverTooltipTextNodeBounds { get; init; }

  /// <summary>
  ///     Gets or sets the popup-body geometry diagnostic delegate.
  /// </summary>
  public required LogPopupBodyHoverGeometryDecisionDelegate
      LogPopupBodyHoverGeometryDecision { get; init; }
}

// <copyright file="QuestAddonWiring.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Persistence;

namespace Echoglossian;

public partial class Echoglossian
{
  /// <summary>
  ///     Builds the shared dependency bundle for standalone quest handlers.
  /// </summary>
  /// <returns>The reusable quest-handler dependency bundle.</returns>
  private unsafe QuestAddonHandlerDependencies CreateQuestAddonHandlerDependencies()
  {
    return new QuestAddonHandlerDependencies
    {
      Config = this.configuration,
      TranslationService = TranslationService,
      FindQuestPlate = probe => this.FindQuestPlateForRuntime(probe, byName: false),
      FindQuestPlateByName = probe => this.FindQuestPlateForRuntime(probe, byName: true),
      FindQuestPlateAsync = this.FindQuestPlateAsync,
      FindQuestPlateCacheFirst = this.FindQuestPlateCacheFirst,
      FindQuestPopupText = this.FindQuestPopupTextForRuntime,
      FindQuestPopupTextAsync = this.FindQuestPopupTextAsync,
      InsertQuestPlate = this.PersistInteractiveQuestPlateAsync,
      InsertQuestPopupTextAsync = this.InsertQuestPopupTextData,
      UpdateQuestPlate = this.PersistInteractiveQuestPlateAsync,
      UpdateQuestPlateGameVersion = this.UpdateQuestPlateGameVersion,
      NormalizeText = text => this.RemoveDiacritics(
          text,
          this.SpecialCharsSupportedByGameFont),
      DisableTranslationAccordingToState = this.DisableTranslationAccordingToState,
      TryGetQueuedTranslation = this.TryGetQueuedTranslation,
      QueueTranslation = this.QueueTranslation,
      QueueTranslationBatch = this.QueueTranslationBatch,
      RequestAcceptedQuestPrefetch = this.RequestAcceptedQuestPrefetch,
      RemoveHoverTooltipByPrefix =
          prefix => this.hoverTooltipManager.RemoveByPrefix(prefix),
      RegisterTranslatedHoverTooltipAddon =
          (key, addon, originalText, translatedText, translatedPayloadReady, swapEnabled, forceEnabled, denseHitbox) =>
              this.RegisterTranslatedHoverTooltip(
                  key,
                  addon,
                  originalText,
                  translatedText,
                  translatedPayloadReady,
                  swapEnabled,
                  forceEnabled,
                  denseHitbox),
      RegisterTranslatedHoverTooltipTextNode =
          (key, textNode, originalText, translatedText, translatedPayloadReady, swapEnabled, forceEnabled, denseHitbox) =>
              this.RegisterTranslatedHoverTooltip(
                  key,
                  textNode,
                  originalText,
                  translatedText,
                  translatedPayloadReady,
                  swapEnabled,
                  forceEnabled,
                  denseHitbox),
      RegisterTranslatedHoverTooltipResNode =
          (key, node, originalText, translatedText, translatedPayloadReady, swapEnabled, forceEnabled, denseHitbox) =>
              this.RegisterTranslatedHoverTooltip(
                  key,
                  node,
                  originalText,
                  translatedText,
                  translatedPayloadReady,
                  swapEnabled,
                  forceEnabled,
                  denseHitbox),
      RegisterTranslatedHoverTooltipBounds =
          (key, topLeft, bottomRight, originalText, translatedText, translatedPayloadReady, swapEnabled, forceEnabled) =>
              this.RegisterTranslatedHoverTooltip(
                  key,
                  topLeft,
                  bottomRight,
                  originalText,
                  translatedText,
                  translatedPayloadReady,
                  swapEnabled,
                  forceEnabled),
      RegisterTranslatedHoverTooltipTextNodeBounds =
          (key, topLeft, bottomRight, textNode, originalText, translatedText, translatedPayloadReady, swapEnabled, forceEnabled) =>
              this.RegisterTranslatedHoverTooltip(
                  key,
                  topLeft,
                  bottomRight,
                  textNode,
                  originalText,
                  translatedText,
                  translatedPayloadReady,
                  swapEnabled,
                  forceEnabled),
      LogPopupBodyHoverGeometryDecision =
          (key, preferredHoverNodeKind, preferredTopLeft, preferredBottomRight, explicitBoundsBuilt, explicitTopLeft, explicitBottomRight, finalAnchorKind) =>
              this.hoverTooltipManager.LogBodyGeometryDecision(
                  key,
                  preferredHoverNodeKind,
                  preferredTopLeft,
                  preferredBottomRight,
                  explicitBoundsBuilt,
                  explicitTopLeft,
                  explicitBottomRight,
                  finalAnchorKind),
    };
  }

  /// <summary>
  ///     Resolves a committed QuestPlate cache projection and admits exactly
  ///     one shared interactive read for a cache miss without blocking an
  ///     addon callback.
  /// </summary>
  /// <param name="questPlate">The managed QuestPlate lookup payload.</param>
  /// <param name="sourceLanguage">The operation-captured source identity.</param>
  /// <returns>A committed cloned projection when present; otherwise null.</returns>
  private QuestPlate? FindQuestPlateCacheFirst(
      QuestPlate questPlate,
      SourceClientLanguage sourceLanguage)
  {
    return this.FindQuestPlateCacheFirst(
        questPlate,
        sourceLanguage,
        onCompleted: null,
        out _);
  }

  /// <summary>
  ///     Resolves a committed QuestPlate projection and optionally requests
  ///     one consumer refresh after an asynchronous cache publication.
  /// </summary>
  /// <param name="questPlate">The managed QuestPlate lookup payload.</param>
  /// <param name="sourceLanguage">The operation-captured source identity.</param>
  /// <param name="onCompleted">
  ///     The consumer refresh action to run on the framework thread after a
  ///     current-generation row is published.
  /// </param>
  /// <param name="completedWithoutTitle">Whether the canonical read completed without a translated title.</param>
  /// <returns>A committed cloned projection when present; otherwise null.</returns>
  private QuestPlate? FindQuestPlateCacheFirst(
      QuestPlate questPlate,
      SourceClientLanguage sourceLanguage,
      Action? onCompleted,
      out bool completedWithoutTitle)
  {
    ArgumentNullException.ThrowIfNull(questPlate);
    completedWithoutTitle = false;
    var targetLanguage = RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(
        this.configuration.Lang);
    if (string.IsNullOrWhiteSpace(targetLanguage))
    {
      return null;
    }

    var scope = new TranslationReuseScope(
        sourceLanguage.PersistenceCode,
        targetLanguage,
        questPlate.TranslationEngine ?? this.configuration.ChosenTransEngine,
        this.configuration.TranslateAlreadyTranslatedTexts);

    if (this.questPlateRuntimeCache.TryGet(questPlate, scope, out var cached))
    {
      completedWithoutTitle = string.IsNullOrWhiteSpace(cached.TranslatedQuestName);
      return cached;
    }

    var writer = this.questPlatePersistenceWriter;
    if (writer is null)
    {
      return null;
    }

    var operationGeneration = this.questPlateRuntimeCache.Generation;
    _ = writer.TryFind(
        questPlate,
        scope,
        PersistencePriority.Interactive,
        out var completion);
    var completed = completion.IsCompletedSuccessfully;
    completedWithoutTitle = completed &&
        completion.Result.Status == PersistenceCompletionStatus.Succeeded &&
        string.IsNullOrWhiteSpace(completion.Result.Value?.TranslatedQuestName);
    if (onCompleted is not null && !completed)
    {
      _ = this.RequestQuestPlateConsumerRefreshAsync(
          completion,
          operationGeneration,
          onCompleted);
    }

    return this.questPlateRuntimeCache.TryGet(questPlate, scope, out cached)
        ? cached
        : null;
  }

  /// <summary>
  ///     Requests one framework-thread refresh after the shared reader
  ///     publishes a current-generation QuestPlate projection.
  /// </summary>
  /// <param name="completion">The asynchronous shared read completion.</param>
  /// <param name="operationGeneration">The captured cache generation.</param>
  /// <param name="onCompleted">The consumer refresh action.</param>
  /// <returns>A task representing refresh scheduling.</returns>
  private async Task RequestQuestPlateConsumerRefreshAsync(
      Task<PersistenceReadResult<QuestPlate?>> completion,
      long operationGeneration,
      Action onCompleted)
  {
    PersistenceReadResult<QuestPlate?> result;
    try
    {
      result = await completion.ConfigureAwait(false);
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Warning(
          $"Quest-marker Tooltip cache read failed before refresh: {exception.Message}");
      return;
    }

    if (result.Status != PersistenceCompletionStatus.Succeeded ||
        operationGeneration != this.questPlateRuntimeCache.Generation ||
        !ReferenceEquals(activeInstance, this))
    {
      return;
    }

    await FrameworkInterface.RunOnFrameworkThread(() =>
    {
      if (operationGeneration == this.questPlateRuntimeCache.Generation &&
          ReferenceEquals(activeInstance, this))
      {
        onCompleted();
      }
    }).ConfigureAwait(false);
  }

  /// <summary>
  ///     Resolves a level-prefixed map-marker Tooltip through the canonical
  ///     QuestPlate cache and shared asynchronous persistence reader.
  /// </summary>
  /// <param name="sourceText">The game-owned Tooltip text.</param>
  /// <param name="sourceLanguage">The operation-captured source language.</param>
  /// <param name="onCompleted">
  ///     The refresh action to request after current-generation cache
  ///     publication, if the consumer needs one.
  /// </param>
  /// <returns>
  ///     The recognized marker state and its committed translation when ready.
  /// </returns>
  private QuestTooltipTextResolution ResolveQuestTooltipTextCacheFirst(
      string sourceText,
      SourceClientLanguage sourceLanguage,
      Action? onCompleted)
  {
    if (!QuestTooltipTextHelper.TryResolveMarker(
            sourceText,
            static candidate => QuestLuminaResolver.TryResolveQuestId(
                candidate,
                out var questId)
                ? questId
                : null,
            out var marker))
    {
      return QuestTooltipTextResolution.NotQuestMarker;
    }

    var targetLanguage = RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(
        this.configuration.Lang);
    var lookup = new QuestPlate(
        marker.QuestName,
        originalQuestMessage: null,
        sourceLanguage.PersistenceCode,
        translatedQuestName: null,
        translatedQuestMessage: null,
        marker.QuestId,
        targetLanguage,
        this.configuration.ChosenTransEngine,
        createdDate: null,
        updatedDate: null);
    var stored = this.FindQuestPlateCacheFirst(
        lookup,
        sourceLanguage,
        onCompleted,
        out var completedWithoutTitle);
    if (string.IsNullOrWhiteSpace(stored?.TranslatedQuestName))
    {
      return completedWithoutTitle
          ? QuestTooltipTextResolution.Missing
          : QuestTooltipTextResolution.Pending;
    }

    return QuestTooltipTextResolution.Resolved(
        QuestTooltipTextHelper.BuildTranslatedText(
            marker,
            stored.TranslatedQuestName));
  }
}

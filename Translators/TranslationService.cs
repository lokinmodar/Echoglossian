// <copyright file="TranslationService.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Helpers;
using Echoglossian.Translators.OpenAI;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Echoglossian.Translators;

/// <summary>
///     Provides translation services using various translation engines.
/// </summary>
public class TranslationService
{
  internal const string KnownFailureCacheReason = "known-failure-cache";
  private const string EmptyResultFailureReason = "empty-result";
  private static readonly TimeSpan TransientFailureTtl = TimeSpan.FromSeconds(30);
  private static readonly TimeSpan DialogueReviewTimeout = TimeSpan.FromSeconds(5);
  private readonly ConcurrentDictionary<int, byte> describedMetricEngines = new();
  private readonly ConcurrentDictionary<int, ITranslator> translatorsByEngine = new();
  private readonly Action<string>? debugLog;
  private readonly Func<string, string, string, int, bool>? isKnownFailedTranslation;
  private readonly Func<string, string, string, int, bool>? isKnownPersistentFailedTranslation;
  private readonly Action<string, string, string, int, string, string?>? recordFailedTranslation;
  private readonly Action<int, TranslationRequestMetricOutcome, TimeSpan, string?, bool>? recordTranslationMetric;
  private readonly Action<string, string, string, int, string, TimeSpan>? recordTransientFailedTranslation;
  private readonly Action<int, TranslationFailureClassification>? reportTranslationFailure;
  private readonly Config? runtimeConfig;
  private readonly IPluginLog? runtimePluginLog;
  private readonly Func<string, string> sanitizeText;
  private readonly Func<string, SourceClientLanguage?> sourceLanguageResolver;
  private readonly int translationEngineId = -1;
  private readonly Func<TranslationSurfaceGroup, TranslatorResolution> translatorResolver;
  private readonly bool waitForRuntimePersistencePreload;

  /// <summary>
  ///     Initializes a new instance of the <see cref="TranslationService" /> class.
  /// </summary>
  /// <param name="config">The configuration settings for the translation service.</param>
  /// <param name="pluginLog">The plugin logger for logging purposes.</param>
  /// <param name="sanitizer">
  ///     The sanitizer used to clean input text before
  ///     translation.
  /// </param>
  public TranslationService(
      Config config,
      IPluginLog pluginLog,
      Sanitizer sanitizer)
  {
    this.debugLog = message => PluginRuntimeLog.Debug(pluginLog, message);
    this.sanitizeText = sanitizer.Sanitize;
    this.sourceLanguageResolver = ResolveCurrentSourceLanguage;
    this.waitForRuntimePersistencePreload = true;
    var chosenEngine = (Echoglossian.TransEngines)config.ChosenTransEngine;
    this.translationEngineId = (int)chosenEngine;
    // A new service captures new model settings. Keep its cooldowns separate even if an old request finishes late.
    var llmFailureScope = new object();
    this.isKnownFailedTranslation = (sourceText, sourceLanguage, targetLanguage, engine) =>
        TranslationFailureCacheManager.Contains(sourceText, sourceLanguage, targetLanguage, engine,
            row => IsFailureApplicableToGoogleVariant(row, config),
            llmFailureScope);
    this.isKnownPersistentFailedTranslation = (sourceText, sourceLanguage, targetLanguage, engine) =>
        TranslationFailureCacheManager.ContainsPersistent(sourceText, sourceLanguage, targetLanguage, engine,
            row => IsFailureApplicableToGoogleVariant(row, config));
    this.recordFailedTranslation =
        (sourceText, sourceLanguage, targetLanguage, translationEngine, failureReason, originContext) =>
            TranslationFailurePersistenceRuntime.RecordFailure(sourceText, sourceLanguage, targetLanguage,
                translationEngine, failureReason, originContext);
    this.recordTransientFailedTranslation =
        (sourceText, sourceLanguage, targetLanguage, translationEngine, failureReason, ttl) =>
            TranslationFailureCacheManager.RememberTransientFailure(
                sourceText,
                sourceLanguage,
                targetLanguage,
                translationEngine,
                failureReason,
                ttl,
                LlmSurfaceGroupRoutingPolicy.IsLlmEngine((Echoglossian.TransEngines)translationEngine)
                    ? llmFailureScope
                    : null);
    this.recordTranslationMetric =
        (translationEngine, outcome, latency, failureReason, usedDialogueContext) =>
            TranslatorMetricsCollector.Record(
                translationEngine,
                outcome,
                latency,
                failureReason,
                usedDialogueContext);
    this.reportTranslationFailure =
        Echoglossian.ReportRuntimeTranslationFailure;

    if (chosenEngine == Echoglossian.TransEngines.All)
    {
      this.translatorResolver = _ => new TranslatorResolution(
          this.translationEngineId,
          new UnavailableTranslator());
      return;
    }

    TranslatorMetricsCollector.DescribeEngine(
        this.translationEngineId,
        ResolveMetricsProviderName(chosenEngine, config),
        ResolveMetricsModelName(chosenEngine, config));

    this.runtimeConfig = config;
    this.runtimePluginLog = pluginLog;
    this.translatorsByEngine[this.translationEngineId] =
        this.CreateTranslatorSafely(chosenEngine);
    this.describedMetricEngines.TryAdd(this.translationEngineId, 0);
    this.translatorResolver = this.ResolveConfiguredTranslator;
  }

  /// <summary>
  ///     Initializes a new instance of the <see cref="TranslationService" /> class
  ///     with test-friendly dependencies.
  /// </summary>
  /// <param name="sanitizeText">The sanitizer delegate to apply before translation.</param>
  /// <param name="translator">The translator implementation to use.</param>
  internal TranslationService(
      Func<string, string> sanitizeText,
      ITranslator translator,
      int translationEngine = (int)Echoglossian.TransEngines.Google,
      Func<string, string, string, int, bool>? isKnownFailedTranslation = null,
      Action<string, string, string, int, string, string?>? recordFailedTranslation = null,
      Action<int, TranslationRequestMetricOutcome, TimeSpan, string?, bool>? recordTranslationMetric = null,
      Action<string, string, string, int, string, TimeSpan>? recordTransientFailedTranslation = null,
      Action<int, TranslationFailureClassification>? reportTranslationFailure = null,
      Func<TranslationSurfaceGroup, TranslatorResolution>? translatorResolver = null,
      Func<string, SourceClientLanguage?>? sourceLanguageResolver = null,
      Action<string>? debugLog = null)
  {
    this.debugLog = debugLog;
    this.sanitizeText = sanitizeText;
    this.translationEngineId = translationEngine;
    this.isKnownFailedTranslation = isKnownFailedTranslation;
    // Test callers that inject the broad runtime cache must still let broker
    // retries bypass transient entries. The production constructor supplies
    // its persistent lookup explicitly above.
    this.isKnownPersistentFailedTranslation = null;
    this.recordFailedTranslation = recordFailedTranslation;
    this.recordTranslationMetric = recordTranslationMetric;
    this.recordTransientFailedTranslation = recordTransientFailedTranslation;
    this.reportTranslationFailure = reportTranslationFailure;
    this.sourceLanguageResolver = sourceLanguageResolver ??
                                  ResolveExplicitSourceLanguage;
    this.waitForRuntimePersistencePreload = false;
    this.translatorResolver = translatorResolver ??
                              (_ => new TranslatorResolution(
                                  this.translationEngineId,
                                  translator));
  }

  /// <summary>
  ///     Translates the given text from the source language to the target language
  ///     synchronously.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">Source text language.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="originContext">Optional explicit origin context for diagnostics and persistence.</param>
  /// <param name="callerMemberName">The caller member name when no explicit origin context is provided.</param>
  /// <param name="callerFilePath">The caller file path when no explicit origin context is provided.</param>
  /// <returns>The translated text as a string.</returns>
  public string Translate(
      string text,
      string sourceLanguage,
      string targetLanguage,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return this.Translate(
        text,
        sourceLanguage,
        targetLanguage,
        TranslationSurfaceGroup.Default,
        originContext,
        callerMemberName,
        callerFilePath);
  }

  /// <summary>
  ///     Translates the given text from the source language to the target
  ///     language synchronously using the specified translation surface group.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">Source text language.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="originContext">Optional explicit origin context for diagnostics and persistence.</param>
  /// <param name="callerMemberName">The caller member name when no explicit origin context is provided.</param>
  /// <param name="callerFilePath">The caller file path when no explicit origin context is provided.</param>
  /// <returns>The translated text as a string.</returns>
  public string Translate(
      string text,
      string sourceLanguage,
      string targetLanguage,
      TranslationSurfaceGroup surfaceGroup,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return this.TranslateCore(
        text,
        sourceLanguage,
        targetLanguage,
        surfaceGroup,
        capturedSourceLanguage: null,
        originContext,
        callerMemberName,
        callerFilePath);
  }

  /// <summary>
  ///     Translates text synchronously using an operation-captured source
  ///     persistence identity and provider code.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="originContext">Optional explicit origin context.</param>
  /// <param name="callerMemberName">The caller member name.</param>
  /// <param name="callerFilePath">The caller file path.</param>
  /// <returns>The translated text, or the sanitized source when unresolved.</returns>
  public string Translate(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return this.TranslateCore(
        text,
        sourceLanguage.ProviderCode,
        targetLanguage,
        TranslationSurfaceGroup.Default,
        sourceLanguage,
        originContext,
        callerMemberName,
        callerFilePath);
  }

  /// <summary>Returns only accepted quest translations so a display fallback cannot become a stored quest field.</summary>
  /// <param name="text">The original quest field.</param>
  /// <param name="sourceLanguage">The captured client language.</param>
  /// <param name="targetLanguage">The destination captured for the quest row.</param>
  /// <param name="translationEngine">The primary engine captured for this operation.</param>
  /// <param name="originContext">The quest surface or prefetch operation.</param>
  /// <returns>The accepted text, or an empty string when no translation is available.</returns>
  internal async Task<string> TranslateQuestTextAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      int? translationEngine,
      string originContext)
  {
    if (!translationEngine.HasValue)
    {
      return string.Empty;
    }

    var resolution = this.CaptureTranslatorResolution(translationEngine.Value, TranslationSurfaceGroup.Default);
    var result = await this.TranslateAsyncAcceptedCore(
        text, sourceLanguage.ProviderCode, targetLanguage, null, TranslationSurfaceGroup.Default,
        sourceLanguage, originContext, nameof(this.TranslateQuestTextAsync), string.Empty,
        CancellationToken.None, resolution).ConfigureAwait(false);
    return result.Succeeded ? result.Text : string.Empty;
  }

  /// <summary>
  ///     Translates a complete named field set through one engine-appropriate
  ///     request when the response preserves its field transport.
  /// </summary>
  /// <param name="fields">The named fields to translate.</param>
  /// <param name="sourceLanguage">The operation-captured source contract.</param>
  /// <param name="targetLanguage">The target translation language.</param>
  /// <param name="originContext">The optional explicit origin context.</param>
  /// <param name="cancellationToken">The cancellation token for the operation.</param>
  /// <returns>The complete translated field result.</returns>
  public async Task<TranslationFieldBatchResult> TranslateFieldsAsync(
      IReadOnlyList<TranslationField> fields,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      string? originContext = null,
      CancellationToken cancellationToken = default)
  {
    return await this.TranslateFieldsAsync(fields, sourceLanguage, targetLanguage,
        this.ResolveTranslator(TranslationSurfaceGroup.Default), originContext, cancellationToken).ConfigureAwait(false);
  }

  /// <summary>Translates fields using the operation-captured engine resolution.</summary>
  /// <param name="fields">The named fields to translate.</param>
  /// <param name="sourceLanguage">The captured source contract.</param>
  /// <param name="targetLanguage">The captured target language.</param>
  /// <param name="translatorResolution">The captured translator and engine identity.</param>
  /// <param name="originContext">The diagnostic origin.</param>
  /// <param name="cancellationToken">The operation cancellation token.</param>
  /// <returns>The complete translated field result.</returns>
  internal async Task<TranslationFieldBatchResult> TranslateFieldsAsync(
      IReadOnlyList<TranslationField> fields,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      TranslatorResolution translatorResolution,
      string? originContext = null,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(fields);
    ArgumentException.ThrowIfNullOrWhiteSpace(targetLanguage);
    var requestedFields = fields.ToArray();
    var names = new HashSet<string>(StringComparer.Ordinal);
    foreach (var field in requestedFields)
    {
      field.Validate();
      if (!names.Add(field.Name))
      {
        throw new ArgumentException(
            "Translation field names must be unique.",
            nameof(fields));
      }
    }

    cancellationToken.ThrowIfCancellationRequested();
    await this.WaitForRuntimePersistencePreloadAsync(cancellationToken)
        .ConfigureAwait(false);
    if (requestedFields.Length == 0)
    {
      return new TranslationFieldBatchResult([], false);
    }

    if (!this.TryPrepareFieldBatch(
            requestedFields,
            sourceLanguage,
            targetLanguage,
            originContext,
            translatorResolution,
            out var preparedFields))
    {
      return await this.TranslateFieldsIndividuallyAsync(
          requestedFields,
          sourceLanguage,
          targetLanguage,
          originContext,
          cancellationToken,
          translatorResolution).ConfigureAwait(false);
    }

    if (requestedFields.Length == 1)
    {
      return await this.TranslateFieldsIndividuallyAsync(
          requestedFields,
          sourceLanguage,
          targetLanguage,
          originContext,
          cancellationToken,
          translatorResolution,
          usedIndividualFallback: false).ConfigureAwait(false);
    }

    IReadOnlyList<TranslationField> translatedFields = [];
    var stopwatch = Stopwatch.StartNew();
    try
    {
      (_, translatedFields) = await this.TranslateProviderFieldsAsync(
          preparedFields, sourceLanguage, targetLanguage, translatorResolution, cancellationToken).ConfigureAwait(false);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      throw;
    }
    catch (Exception)
    {
      // Existing field callers recover by translating each field individually below.
    }

    if (translatedFields.Count == requestedFields.Length &&
        translatedFields.All(static field => TranslationResultGuard.IsPersistableTranslation(field.Text)))
    {
      stopwatch.Stop();
      this.RecordTranslationMetric(
          new TranslationAcceptanceResult(string.Empty, true, null),
          stopwatch.Elapsed,
          false,
          translatorResolution.TranslationEngineId);
      return new TranslationFieldBatchResult(translatedFields, false);
    }

    stopwatch.Stop();
    this.RecordTranslationMetric(
        new TranslationAcceptanceResult(
            string.Empty,
            false,
            "invalid-field-batch-result"),
        stopwatch.Elapsed,
        false,
        translatorResolution.TranslationEngineId);

    return await this.TranslateFieldsIndividuallyAsync(
        requestedFields,
        sourceLanguage,
        targetLanguage,
        originContext,
        cancellationToken,
        translatorResolution).ConfigureAwait(false);
  }

  /// <summary>Submits one field batch and returns only fields whose boundaries survived translation.</summary>
  private async Task<(string? Raw, IReadOnlyList<TranslationField> Fields)> TranslateProviderFieldsAsync(
      IReadOnlyList<TranslationField> fields,
      SourceClientLanguage source,
      string target,
      TranslatorResolution route,
      CancellationToken cancellationToken)
  {
    var usePipe = UsesPipeFieldTransport(route.TranslationEngineId);
    var payload = usePipe ? TranslationFieldPipeCodec.Encode(fields) : TranslationFieldEnvelopeCodec.Encode(fields);
    var raw = await route.Translator.TranslateAsync(payload, source.ProviderCode, target)
        .WaitAsync(cancellationToken).ConfigureAwait(false);
    IReadOnlyList<TranslationField> decoded;
    var valid = usePipe
        ? TranslationFieldPipeCodec.TryDecode(raw, fields, out decoded)
        : TranslationFieldEnvelopeCodec.TryDecode(raw, fields, out decoded);
    return (raw, valid ? decoded : []);
  }

  /// <summary>Uses the field transport for a named line when the engine has no dialogue response contract.</summary>
  private async Task<StructuredDialogueTranslationResponse?> TranslateNamedLineAsFieldsAsync(
      string speaker,
      string text,
      SourceClientLanguage source,
      string target,
      TranslatorResolution route,
      CancellationToken cancellationToken)
  {
    try
    {
      var (raw, fields) = await this.TranslateProviderFieldsAsync(
          [new TranslationField("Speaker", speaker), new TranslationField("Text", text)],
          source, target, route, cancellationToken).ConfigureAwait(false);
      if (fields.Count == 2)
      {
        return new StructuredDialogueTranslationResponse(fields[0].Text, fields[1].Text);
      }

      if (!TranslationResultGuard.IsPersistableTranslation(raw))
      {
        return raw == null ? null : new StructuredDialogueTranslationResponse(string.Empty, raw);
      }
    }
    catch (GoogleV2NoTranslationException)
    {
      // A dictionary miss for the combined input does not establish a miss for the line itself.
    }

    // The boundaries were lost. Recover the body once and leave the native speaker alone.
    cancellationToken.ThrowIfCancellationRequested();
    var body = await route.Translator.TranslateAsync(text, source.ProviderCode, target)
        .WaitAsync(cancellationToken).ConfigureAwait(false);
    return body == null ? null : new StructuredDialogueTranslationResponse(string.Empty, body);
  }

  /// <summary>Translates a visible dialogue line and its optional speaker using the operation's captured route.</summary>
  internal async Task<StructuredDialogueTranslationResponse> TranslateDialogueLineAsync(
      string text,
      string speaker,
      bool translateSpeaker,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      DialogueTranslationContext? dialogueContext,
      TranslatorResolution translatorResolution,
      CancellationToken cancellationToken,
      string originContext)
  {
    var (name, shouldTranslateName) = this.CheckTextToTranslate(speaker);
    var requestedSpeaker = translateSpeaker && shouldTranslateName ? name : null;
    if (translatorResolution.Translator is IDialogueContextAwareTranslator)
    {
      // Manual retranslation still uses the dialogue format and glossary, without live session history.
      dialogueContext = dialogueContext is { } captured
          ? captured with { SpeakerName = requestedSpeaker ?? captured.SpeakerName }
          : new DialogueTranslationContext(originContext, string.Empty, requestedSpeaker ?? string.Empty, []);
    }

    var result = await this.TranslateAsyncAcceptedCore(
        text, sourceLanguage.ProviderCode, targetLanguage, dialogueContext, TranslationSurfaceGroup.Dialogue,
        sourceLanguage, originContext, nameof(this.TranslateDialogueLineAsync), string.Empty,
        cancellationToken, translatorResolution, requestedSpeaker).ConfigureAwait(false);
    // The generic display fallback can change whitespace. It is never a translated native body.
    return result.Succeeded && TranslationPersistenceGuard.IsUsableDialogueTranslation(
        text, result.Text, sourceLanguage.PersistenceCode, targetLanguage)
        ? new StructuredDialogueTranslationResponse(result.Speaker ?? string.Empty, result.Text)
        : new StructuredDialogueTranslationResponse(string.Empty, string.Empty);
  }

  /// <summary>Reviews a live Google draft for display while preserving the primary translation in storage.</summary>
  internal async Task<string> ReviewDialogueDraftAsync(
      string originalText,
      string translatedText,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      int? producingEngine,
      TranslatorResolution translatorResolution,
      CancellationToken cancellationToken)
  {
    cancellationToken.ThrowIfCancellationRequested();
    if (translatorResolution.Reviewer is not { } reviewer ||
        producingEngine != (int)Echoglossian.TransEngines.Google ||
        translatorResolution.TranslationEngineId != (int)Echoglossian.TransEngines.Google ||
        string.IsNullOrWhiteSpace(originalText) ||
        string.IsNullOrWhiteSpace(sourceLanguage.ProviderCode) ||
        string.IsNullOrWhiteSpace(targetLanguage) ||
        !TranslationResultGuard.IsPersistableTranslation(translatedText) ||
        string.Equals(originalText.Trim(), translatedText.Trim(), StringComparison.Ordinal))
    {
      return translatedText;
    }

    var entries = StructuredDialogueGlossaryStore.GetEntries(
        sourceLanguage.ProviderCode, targetLanguage, out var generation);
    var matches = DialogueGlossaryTermProtector.FindMatches(originalText, entries)
        .Select(static match => match.Entry)
        .Distinct()
        .ToArray();
    if (matches.Length == 0)
    {
      return translatedText;
    }

    var context = new DialogueTranslationContext("GoogleReview", string.Empty, string.Empty, [])
    {
      Mode = translatorResolution.Mode,
      Draft = translatedText,
      Glossary = matches,
      GlossaryGeneration = generation,
    };

    try
    {
      using var review = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
      review.CancelAfter(DialogueReviewTimeout);
      var response = await reviewer.TranslateDialogueAsync(
          originalText, sourceLanguage.ProviderCode, targetLanguage, context, review.Token).ConfigureAwait(false);
      review.Token.ThrowIfCancellationRequested();
      cancellationToken.ThrowIfCancellationRequested();
      if (generation == StructuredDialogueGlossaryStore.Generation &&
          response is { } result &&
          context.CanCache(originalText, result.TextTranslated))
      {
        return result.TextTranslated.Trim();
      }
    }
    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
    {
      // An optional reviewer cannot invalidate a usable Google draft or poison its failure cache.
      this.debugLog?.Invoke($"[Dialogue] Glossary review failed ({ex.GetType().Name}). Keeping the primary draft.");
    }

    return translatedText;
  }

  /// <summary>
  ///     Executes one synchronous translation with a resolved source contract.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The requested provider source code.</param>
  /// <param name="targetLanguage">The requested target code.</param>
  /// <param name="surfaceGroup">The translation surface group.</param>
  /// <param name="capturedSourceLanguage">The optional captured source contract.</param>
  /// <param name="originContext">The optional origin context.</param>
  /// <param name="callerMemberName">The caller member name.</param>
  /// <param name="callerFilePath">The caller file path.</param>
  /// <returns>The translated text, or sanitized source text on failure.</returns>
  private string TranslateCore(
      string text,
      string sourceLanguage,
      string targetLanguage,
      TranslationSurfaceGroup surfaceGroup,
      SourceClientLanguage? capturedSourceLanguage,
      string? originContext,
      string callerMemberName,
      string callerFilePath)
  {
    var resolvedOriginContext = ResolveOriginContext(
        originContext,
        callerMemberName,
        callerFilePath);
    this.LogTranslationRequest(
        "Translate",
        text,
        sourceLanguage,
        targetLanguage,
        surfaceGroup,
        resolvedOriginContext);

    var (sanitizedText, shouldTranslate) = this.CheckTextToTranslate(text);
    if (!shouldTranslate)
    {
      return sanitizedText;
    }

    if (!this.TryResolveRequestSourceLanguage(
            sourceLanguage,
            capturedSourceLanguage,
            out var resolvedSourceLanguage) ||
        string.IsNullOrWhiteSpace(
            RuntimeLanguageHelper.NormalizeLanguage(targetLanguage)))
    {
      return sanitizedText;
    }

    if (this.ShouldBypassTranslationDueToMissingLanguageAssets(
            surfaceGroup,
            resolvedOriginContext))
    {
      return sanitizedText;
    }

    if (!this.AreRuntimePersistencePreloadsReady())
    {
      return sanitizedText;
    }

    var startingEllipsis = string.Empty;

    var parsedText = sanitizedText;
    if (sanitizedText.StartsWith("...", StringComparison.Ordinal))
    {
      startingEllipsis = "...";
      parsedText = sanitizedText.Substring(3);
    }

    var normalizedSourceLanguage =
        RuntimeLanguageHelper.NormalizeLanguage(
            resolvedSourceLanguage.PersistenceCode);
    var normalizedTargetLanguage =
        RuntimeLanguageHelper.NormalizeLanguage(targetLanguage);
    var translatorResolution = this.ResolveTranslator(surfaceGroup);
    if (this.IsKnownFailedTranslation(
            parsedText,
            normalizedSourceLanguage,
            normalizedTargetLanguage,
            translatorResolution.TranslationEngineId))
    {
      this.recordTranslationMetric?.Invoke(
          translatorResolution.TranslationEngineId,
          TranslationRequestMetricOutcome.ShortCircuited,
          TimeSpan.Zero,
          KnownFailureCacheReason,
          false);
      return sanitizedText;
    }

    var stopwatch = Stopwatch.StartNew();
    string? finalDialogueText;
    try
    {
      finalDialogueText = translatorResolution.Translator.Translate(
          parsedText,
          resolvedSourceLanguage.ProviderCode,
          targetLanguage);
    }
    catch (GoogleV2NoTranslationException)
    {
      finalDialogueText = GoogleTranslator.V2NoTranslationMarker;
    }
    var acceptanceResult = this.AcceptTranslatedResultOrFallback(
        finalDialogueText,
        parsedText,
        sanitizedText,
        normalizedSourceLanguage,
        normalizedTargetLanguage,
        resolvedOriginContext,
        translatorResolution.TranslationEngineId);
    stopwatch.Stop();
    this.RecordTranslationMetric(
        acceptanceResult,
        stopwatch.Elapsed,
        false,
        translatorResolution.TranslationEngineId);
    finalDialogueText = acceptanceResult.Text;

    return string.IsNullOrEmpty(startingEllipsis) ||
           string.Equals(finalDialogueText, sanitizedText, StringComparison.Ordinal)
        ? finalDialogueText
        : startingEllipsis + finalDialogueText;
  }

  /// <summary>
  ///     Translates the given text from the source language to the target language
  ///     asynchronously.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">Source text language.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="originContext">Optional explicit origin context for diagnostics and persistence.</param>
  /// <param name="callerMemberName">The caller member name when no explicit origin context is provided.</param>
  /// <param name="callerFilePath">The caller file path when no explicit origin context is provided.</param>
  /// <returns>
  ///     A task that represents the asynchronous operation. The task result
  ///     contains the translated text as a string.
  /// </returns>
  public async Task<string> TranslateAsync(
      string text,
      string sourceLanguage,
      string targetLanguage,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsync(
        text,
        sourceLanguage,
        targetLanguage,
        null,
        TranslationSurfaceGroup.Default,
        CancellationToken.None,
        originContext,
        callerMemberName,
        callerFilePath).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text asynchronously while observing cancellation.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">Source text language.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="cancellationToken">Token that cancels waiting for the provider result.</param>
  /// <param name="originContext">Optional explicit origin context for diagnostics and persistence.</param>
  /// <param name="callerMemberName">The caller member name when no explicit origin context is provided.</param>
  /// <param name="callerFilePath">The caller file path when no explicit origin context is provided.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  public async Task<string> TranslateAsync(
      string text,
      string sourceLanguage,
      string targetLanguage,
      CancellationToken cancellationToken,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsync(
        text,
        sourceLanguage,
        targetLanguage,
        null,
        TranslationSurfaceGroup.Default,
        cancellationToken,
        originContext,
        callerMemberName,
        callerFilePath).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text asynchronously using an operation-captured source
  ///     persistence identity and provider code.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="originContext">Optional explicit origin context.</param>
  /// <param name="callerMemberName">The caller member name.</param>
  /// <param name="callerFilePath">The caller file path.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  public async Task<string> TranslateAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage.ProviderCode,
        targetLanguage,
        null,
        TranslationSurfaceGroup.Default,
        sourceLanguage,
        originContext,
        callerMemberName,
        callerFilePath,
        CancellationToken.None).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text asynchronously using a captured source contract while
  ///     observing cancellation.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="cancellationToken">Token that cancels waiting for the provider result.</param>
  /// <param name="originContext">Optional explicit origin context.</param>
  /// <param name="callerMemberName">The caller member name.</param>
  /// <param name="callerFilePath">The caller file path.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  public async Task<string> TranslateAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      CancellationToken cancellationToken,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage.ProviderCode,
        targetLanguage,
        null,
        TranslationSurfaceGroup.Default,
        sourceLanguage,
        originContext,
        callerMemberName,
        callerFilePath,
        cancellationToken).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates the given text from the source language to the target
  ///     language asynchronously using the specified translation surface group.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">Source text language.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="originContext">Optional explicit origin context for diagnostics and persistence.</param>
  /// <param name="callerMemberName">The caller member name when no explicit origin context is provided.</param>
  /// <param name="callerFilePath">The caller file path when no explicit origin context is provided.</param>
  /// <returns>
  ///     A task that represents the asynchronous operation. The task result
  ///     contains the translated text as a string.
  /// </returns>
  public async Task<string> TranslateAsync(
      string text,
      string sourceLanguage,
      string targetLanguage,
      TranslationSurfaceGroup surfaceGroup,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsync(
        text,
        sourceLanguage,
        targetLanguage,
        null,
        surfaceGroup,
        CancellationToken.None,
        originContext,
        callerMemberName,
        callerFilePath).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text asynchronously for a surface group while observing cancellation.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">Source text language.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="cancellationToken">Token that cancels waiting for the provider result.</param>
  /// <param name="originContext">Optional explicit origin context for diagnostics and persistence.</param>
  /// <param name="callerMemberName">The caller member name when no explicit origin context is provided.</param>
  /// <param name="callerFilePath">The caller file path when no explicit origin context is provided.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  public async Task<string> TranslateAsync(
      string text,
      string sourceLanguage,
      string targetLanguage,
      TranslationSurfaceGroup surfaceGroup,
      CancellationToken cancellationToken,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsync(
        text,
        sourceLanguage,
        targetLanguage,
        null,
        surfaceGroup,
        cancellationToken,
        originContext,
        callerMemberName,
        callerFilePath).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text asynchronously for a surface group using an
  ///     operation-captured source contract.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="originContext">Optional explicit origin context.</param>
  /// <param name="callerMemberName">The caller member name.</param>
  /// <param name="callerFilePath">The caller file path.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  public async Task<string> TranslateAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      TranslationSurfaceGroup surfaceGroup,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage.ProviderCode,
        targetLanguage,
        null,
        surfaceGroup,
        sourceLanguage,
        originContext,
        callerMemberName,
        callerFilePath,
        CancellationToken.None).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text asynchronously for a surface group using a captured
  ///     source contract while observing cancellation.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="cancellationToken">Token that cancels waiting for the provider result.</param>
  /// <param name="originContext">Optional explicit origin context.</param>
  /// <param name="callerMemberName">The caller member name.</param>
  /// <param name="callerFilePath">The caller file path.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  public async Task<string> TranslateAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      TranslationSurfaceGroup surfaceGroup,
      CancellationToken cancellationToken,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage.ProviderCode,
        targetLanguage,
        null,
        surfaceGroup,
        sourceLanguage,
        originContext,
        callerMemberName,
        callerFilePath,
        cancellationToken).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text using a translator resolution captured before the
  ///     owning asynchronous operation began.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="translatorResolution">
  /// The engine and translator instance captured for the operation.
  /// </param>
  /// <param name="originContext">Optional explicit origin context.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  internal async Task<string> TranslateAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      TranslationSurfaceGroup surfaceGroup,
      TranslatorResolution translatorResolution,
      string? originContext = null)
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage.ProviderCode,
        targetLanguage,
        null,
        surfaceGroup,
        sourceLanguage,
        originContext,
        callerMemberName: string.Empty,
        callerFilePath: string.Empty,
        CancellationToken.None,
        translatorResolution).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text using a captured translator resolution while observing cancellation.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="translatorResolution">The engine and translator instance captured for the operation.</param>
  /// <param name="cancellationToken">Token that cancels waiting for the provider result.</param>
  /// <param name="originContext">Optional explicit origin context.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  internal async Task<string> TranslateAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      TranslationSurfaceGroup surfaceGroup,
      TranslatorResolution translatorResolution,
      CancellationToken cancellationToken,
      string? originContext = null)
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage.ProviderCode,
        targetLanguage,
        null,
        surfaceGroup,
        sourceLanguage,
        originContext,
        callerMemberName: string.Empty,
        callerFilePath: string.Empty,
        cancellationToken,
        translatorResolution).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates the given text from the source language to the target language
  ///     asynchronously with optional runtime-only short-lived dialogue context.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">Source text language.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="dialogueContext">Optional runtime-only short-lived dialogue context.</param>
  /// <param name="originContext">Optional explicit origin context for diagnostics and persistence.</param>
  /// <param name="callerMemberName">The caller member name when no explicit origin context is provided.</param>
  /// <param name="callerFilePath">The caller file path when no explicit origin context is provided.</param>
  /// <returns>
  ///     A task that represents the asynchronous operation. The task result
  ///     contains the translated text as a string.
  /// </returns>
  public async Task<string> TranslateAsync(
      string text,
      string sourceLanguage,
      string targetLanguage,
      DialogueTranslationContext? dialogueContext,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsync(
        text,
        sourceLanguage,
        targetLanguage,
        dialogueContext,
        TranslationSurfaceGroup.Default,
        CancellationToken.None,
        originContext,
        callerMemberName,
        callerFilePath).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text asynchronously with dialogue context while observing cancellation.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">Source text language.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="dialogueContext">Optional runtime-only short-lived dialogue context.</param>
  /// <param name="cancellationToken">Token that cancels waiting for the provider result.</param>
  /// <param name="originContext">Optional explicit origin context for diagnostics and persistence.</param>
  /// <param name="callerMemberName">The caller member name when no explicit origin context is provided.</param>
  /// <param name="callerFilePath">The caller file path when no explicit origin context is provided.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  public async Task<string> TranslateAsync(
      string text,
      string sourceLanguage,
      string targetLanguage,
      DialogueTranslationContext? dialogueContext,
      CancellationToken cancellationToken,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsync(
        text,
        sourceLanguage,
        targetLanguage,
        dialogueContext,
        TranslationSurfaceGroup.Default,
        cancellationToken,
        originContext,
        callerMemberName,
        callerFilePath).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text asynchronously with dialogue context and an
  ///     operation-captured source contract.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="dialogueContext">Optional runtime-only dialogue context.</param>
  /// <param name="originContext">Optional explicit origin context.</param>
  /// <param name="callerMemberName">The caller member name.</param>
  /// <param name="callerFilePath">The caller file path.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  public async Task<string> TranslateAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      DialogueTranslationContext? dialogueContext,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage.ProviderCode,
        targetLanguage,
        dialogueContext,
        TranslationSurfaceGroup.Default,
        sourceLanguage,
        originContext,
        callerMemberName,
        callerFilePath,
        CancellationToken.None).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text asynchronously with dialogue context and a captured
  ///     source contract while observing cancellation.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="dialogueContext">Optional runtime-only dialogue context.</param>
  /// <param name="cancellationToken">Token that cancels waiting for the provider result.</param>
  /// <param name="originContext">Optional explicit origin context.</param>
  /// <param name="callerMemberName">The caller member name.</param>
  /// <param name="callerFilePath">The caller file path.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  public async Task<string> TranslateAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      DialogueTranslationContext? dialogueContext,
      CancellationToken cancellationToken,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage.ProviderCode,
        targetLanguage,
        dialogueContext,
        TranslationSurfaceGroup.Default,
        sourceLanguage,
        originContext,
        callerMemberName,
        callerFilePath,
        cancellationToken).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates dialogue text using a translator resolution captured before
  ///     the owning asynchronous operation began.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="dialogueContext">Optional runtime-only dialogue context.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="translatorResolution">
  /// The engine and translator instance captured for the operation.
  /// </param>
  /// <param name="originContext">Optional explicit origin context.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  internal async Task<string> TranslateAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      DialogueTranslationContext? dialogueContext,
      TranslationSurfaceGroup surfaceGroup,
      TranslatorResolution translatorResolution,
      string? originContext = null)
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage.ProviderCode,
        targetLanguage,
        dialogueContext,
        surfaceGroup,
        sourceLanguage,
        originContext,
        callerMemberName: string.Empty,
        callerFilePath: string.Empty,
        CancellationToken.None,
        translatorResolution).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates dialogue text using a captured translator resolution while
  ///     observing cancellation.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="dialogueContext">Optional runtime-only dialogue context.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="translatorResolution">The engine and translator instance captured for the operation.</param>
  /// <param name="cancellationToken">Token that cancels waiting for the provider result.</param>
  /// <param name="originContext">Optional explicit origin context.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  internal async Task<string> TranslateAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      DialogueTranslationContext? dialogueContext,
      TranslationSurfaceGroup surfaceGroup,
      TranslatorResolution translatorResolution,
      CancellationToken cancellationToken,
      string? originContext = null)
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage.ProviderCode,
        targetLanguage,
        dialogueContext,
        surfaceGroup,
        sourceLanguage,
        originContext,
        callerMemberName: string.Empty,
        callerFilePath: string.Empty,
        cancellationToken,
        translatorResolution).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates the given text from the source language to the target
  ///     language asynchronously with optional runtime-only short-lived
  ///     dialogue context and a coarse surface-group routing hint.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">Source text language.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="dialogueContext">Optional runtime-only short-lived dialogue context.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="originContext">Optional explicit origin context for diagnostics and persistence.</param>
  /// <param name="callerMemberName">The caller member name when no explicit origin context is provided.</param>
  /// <param name="callerFilePath">The caller file path when no explicit origin context is provided.</param>
  /// <returns>
  ///     A task that represents the asynchronous operation. The task result
  ///     contains the translated text as a string.
  /// </returns>
  public async Task<string> TranslateAsync(
      string text,
      string sourceLanguage,
      string targetLanguage,
      DialogueTranslationContext? dialogueContext,
      TranslationSurfaceGroup surfaceGroup,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage,
        targetLanguage,
        dialogueContext,
        surfaceGroup,
        capturedSourceLanguage: null,
        originContext,
        callerMemberName,
        callerFilePath,
        CancellationToken.None).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text asynchronously with dialogue context and surface
  ///     routing while observing cancellation.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">Source text language.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="dialogueContext">Optional runtime-only short-lived dialogue context.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="cancellationToken">Token that cancels waiting for the provider result.</param>
  /// <param name="originContext">Optional explicit origin context for diagnostics and persistence.</param>
  /// <param name="callerMemberName">The caller member name when no explicit origin context is provided.</param>
  /// <param name="callerFilePath">The caller file path when no explicit origin context is provided.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  public async Task<string> TranslateAsync(
      string text,
      string sourceLanguage,
      string targetLanguage,
      DialogueTranslationContext? dialogueContext,
      TranslationSurfaceGroup surfaceGroup,
      CancellationToken cancellationToken,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage,
        targetLanguage,
        dialogueContext,
        surfaceGroup,
        capturedSourceLanguage: null,
        originContext,
        callerMemberName,
        callerFilePath,
        cancellationToken).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text asynchronously with dialogue and surface routing while
  ///     retaining an operation-captured source contract.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="dialogueContext">Optional runtime-only dialogue context.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="originContext">Optional explicit origin context.</param>
  /// <param name="callerMemberName">The caller member name.</param>
  /// <param name="callerFilePath">The caller file path.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  public async Task<string> TranslateAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      DialogueTranslationContext? dialogueContext,
      TranslationSurfaceGroup surfaceGroup,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage.ProviderCode,
        targetLanguage,
        dialogueContext,
        surfaceGroup,
        sourceLanguage,
        originContext,
        callerMemberName,
        callerFilePath,
        CancellationToken.None).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates text asynchronously with dialogue context, surface routing,
  ///     and a captured source contract while observing cancellation.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">Target translation language.</param>
  /// <param name="dialogueContext">Optional runtime-only dialogue context.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="cancellationToken">Token that cancels waiting for the provider result.</param>
  /// <param name="originContext">Optional explicit origin context.</param>
  /// <param name="callerMemberName">The caller member name.</param>
  /// <param name="callerFilePath">The caller file path.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  public async Task<string> TranslateAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      DialogueTranslationContext? dialogueContext,
      TranslationSurfaceGroup surfaceGroup,
      CancellationToken cancellationToken,
      string? originContext = null,
      [CallerMemberName] string callerMemberName = "",
      [CallerFilePath] string callerFilePath = "")
  {
    return await this.TranslateAsyncCore(
        text,
        sourceLanguage.ProviderCode,
        targetLanguage,
        dialogueContext,
        surfaceGroup,
        sourceLanguage,
        originContext,
        callerMemberName,
        callerFilePath,
        cancellationToken).ConfigureAwait(false);
  }

  /// <summary>
  ///     Translates every field individually using a captured translator
  ///     resolution after batch validation fails.
  /// </summary>
  /// <param name="fields">The fields to translate individually.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">The requested target language.</param>
  /// <param name="originContext">The optional parent origin context.</param>
  /// <param name="cancellationToken">The cancellation token for the operation.</param>
  /// <param name="translatorResolution">The translator resolution captured for the batch.</param>
  /// <returns>The complete individual-fallback result.</returns>
  private async Task<TranslationFieldBatchResult> TranslateFieldsIndividuallyAsync(
      IReadOnlyList<TranslationField> fields,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      string? originContext,
      CancellationToken cancellationToken,
      TranslatorResolution translatorResolution,
      bool usedIndividualFallback = true)
  {
    var translatedFields = new List<TranslationField>(fields.Count);
    foreach (var field in fields)
    {
      var fieldOriginContext = string.IsNullOrWhiteSpace(originContext)
          ? null
          : string.Concat(originContext, "/", field.Name);
      var acceptance = await this.TranslateAsyncAcceptedCore(
          field.Text,
          sourceLanguage.ProviderCode,
          targetLanguage,
          dialogueContext: null,
          TranslationSurfaceGroup.Default,
          sourceLanguage,
          fieldOriginContext,
          callerMemberName: nameof(this.TranslateFieldsAsync),
          callerFilePath: string.Empty,
          cancellationToken,
          translatorResolution).ConfigureAwait(false);
      if (!acceptance.Succeeded &&
          !string.Equals(
              acceptance.FailureReason,
              "google-v2-no-translation",
              StringComparison.Ordinal))
      {
        throw new TranslationFieldRejectedException(
            field.Name,
            acceptance.FailureReason!);
      }

      translatedFields.Add(new TranslationField(field.Name, acceptance.Text));
    }

    return new TranslationFieldBatchResult(translatedFields, usedIndividualFallback);
  }

  /// <summary>
  ///     Determines whether one engine should use the established pipe-based
  ///     direct machine-translation field transport.
  /// </summary>
  /// <param name="translationEngineId">The captured translation engine.</param>
  /// <returns>
  ///     <see langword="true" /> for direct translation engines; otherwise,
  ///     <see langword="false" /> so LLM and unknown engines retain the
  ///     structured envelope.
  /// </returns>
  private static bool UsesPipeFieldTransport(int translationEngineId)
  {
    var engine = (Echoglossian.TransEngines)translationEngineId;
    return Enum.IsDefined(engine) &&
           engine != Echoglossian.TransEngines.All &&
           !LlmSurfaceGroupRoutingPolicy.IsLlmEngine(engine);
  }

  /// <summary>
  ///     Applies the standard translation-service admission guards before one
  ///     field batch reaches a provider.
  /// </summary>
  /// <param name="fields">The requested fields.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="targetLanguage">The requested target language.</param>
  /// <param name="originContext">The optional parent origin context.</param>
  /// <param name="translatorResolution">The captured translator resolution.</param>
  /// <param name="preparedFields">The sanitized provider field request.</param>
  /// <returns>
  ///     <see langword="true" /> when batch admission is safe; otherwise,
  ///     <see langword="false" />.
  /// </returns>
  private bool TryPrepareFieldBatch(
      IReadOnlyList<TranslationField> fields,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      string? originContext,
      TranslatorResolution translatorResolution,
      out IReadOnlyList<TranslationField> preparedFields)
  {
    var prepared = new List<TranslationField>(fields.Count);
    foreach (var field in fields)
    {
      var (sanitizedText, shouldTranslate) = this.CheckTextToTranslate(
          field.Text);
      if (!shouldTranslate ||
          sanitizedText.StartsWith("...", StringComparison.Ordinal))
      {
        preparedFields = [];
        return false;
      }

      prepared.Add(new TranslationField(field.Name, sanitizedText));
    }

    if (!this.TryResolveRequestSourceLanguage(
            sourceLanguage.ProviderCode,
            sourceLanguage,
            out var resolvedSourceLanguage) ||
        string.IsNullOrWhiteSpace(
            RuntimeLanguageHelper.NormalizeLanguage(targetLanguage)))
    {
      preparedFields = [];
      return false;
    }

    var resolvedOriginContext = ResolveOriginContext(
        originContext,
        nameof(this.TranslateFieldsAsync),
        string.Empty);
    if (this.ShouldBypassTranslationDueToMissingLanguageAssets(
            TranslationSurfaceGroup.Default,
            resolvedOriginContext))
    {
      preparedFields = [];
      return false;
    }

    var normalizedSourceLanguage = RuntimeLanguageHelper.NormalizeLanguage(
        resolvedSourceLanguage.PersistenceCode);
    var normalizedTargetLanguage = RuntimeLanguageHelper.NormalizeLanguage(
        targetLanguage);
    if (prepared.Any(field => this.IsKnownFailedTranslation(
            field.Text,
            normalizedSourceLanguage,
            normalizedTargetLanguage,
            translatorResolution.TranslationEngineId)))
    {
      preparedFields = [];
      return false;
    }

    preparedFields = prepared;
    return true;
  }

  /// <summary>
  ///     Executes one asynchronous translation with an optional captured source
  ///     contract.
  /// </summary>
  /// <param name="text">Text to translate.</param>
  /// <param name="sourceLanguage">The requested provider source code.</param>
  /// <param name="targetLanguage">The requested target code.</param>
  /// <param name="dialogueContext">Optional runtime-only dialogue context.</param>
  /// <param name="surfaceGroup">The translation surface group.</param>
  /// <param name="capturedSourceLanguage">The optional captured source contract.</param>
  /// <param name="originContext">The optional origin context.</param>
  /// <param name="callerMemberName">The caller member name.</param>
  /// <param name="callerFilePath">The caller file path.</param>
  /// <param name="cancellationToken">The cancellation token for the operation.</param>
  /// <param name="translatorResolution">The optional previously resolved translator.</param>
  /// <returns>A task containing the translated or sanitized source text.</returns>
  private async Task<string> TranslateAsyncCore(
      string text,
      string sourceLanguage,
      string targetLanguage,
      DialogueTranslationContext? dialogueContext,
      TranslationSurfaceGroup surfaceGroup,
      SourceClientLanguage? capturedSourceLanguage,
      string? originContext,
      string callerMemberName,
      string callerFilePath,
      CancellationToken cancellationToken,
      TranslatorResolution? translatorResolution = null)
  {
    var result = await this.TranslateAsyncAcceptedCore(
        text, sourceLanguage, targetLanguage, dialogueContext, surfaceGroup,
        capturedSourceLanguage, originContext, callerMemberName, callerFilePath,
        cancellationToken, translatorResolution).ConfigureAwait(false);
    return result.Text;
  }

  /// <summary>Runs the normal async translation path while preserving its acceptance outcome for structured callers.</summary>
  /// <param name="text">The requested source text.</param>
  /// <param name="sourceLanguage">The requested provider source code.</param>
  /// <param name="targetLanguage">The requested target code.</param>
  /// <param name="dialogueContext">The optional dialogue context.</param>
  /// <param name="surfaceGroup">The translation surface.</param>
  /// <param name="capturedSourceLanguage">The captured persistence source contract.</param>
  /// <param name="originContext">The optional origin context.</param>
  /// <param name="callerMemberName">The caller member name.</param>
  /// <param name="callerFilePath">The caller file path.</param>
  /// <param name="cancellationToken">The operation cancellation token.</param>
  /// <param name="translatorResolution">The optional captured engine and translator.</param>
  /// <returns>The final text together with explicit acceptance and failure information.</returns>
  /// <param name="requestedSpeaker">The sanitized speaker to translate together with the line.</param>
  private async Task<TranslationAcceptanceResult> TranslateAsyncAcceptedCore(
      string text,
      string sourceLanguage,
      string targetLanguage,
      DialogueTranslationContext? dialogueContext,
      TranslationSurfaceGroup surfaceGroup,
      SourceClientLanguage? capturedSourceLanguage,
      string? originContext,
      string callerMemberName,
      string callerFilePath,
      CancellationToken cancellationToken,
      TranslatorResolution? translatorResolution = null,
      string? requestedSpeaker = null)
  {
    cancellationToken.ThrowIfCancellationRequested();
    var resolvedOriginContext = ResolveOriginContext(
        originContext,
        callerMemberName,
        callerFilePath);
    this.LogTranslationRequest(
        "TranslateAsync",
        text,
        sourceLanguage,
        targetLanguage,
        surfaceGroup,
        resolvedOriginContext);

    var (sanitizedText, shouldTranslate) = this.CheckTextToTranslate(text);
    if (!shouldTranslate)
    {
      return new TranslationAcceptanceResult(sanitizedText, true, null);
    }

    if (!this.TryResolveRequestSourceLanguage(
            sourceLanguage,
            capturedSourceLanguage,
            out var resolvedSourceLanguage) ||
        string.IsNullOrWhiteSpace(
            RuntimeLanguageHelper.NormalizeLanguage(targetLanguage)))
    {
      return new TranslationAcceptanceResult(sanitizedText, false, "invalid-language");
    }

    if (this.ShouldBypassTranslationDueToMissingLanguageAssets(
            surfaceGroup,
            resolvedOriginContext))
    {
      return new TranslationAcceptanceResult(sanitizedText, false, "missing-language-assets");
    }

    await this.WaitForRuntimePersistencePreloadAsync(cancellationToken)
        .ConfigureAwait(false);
    var startingEllipsis = string.Empty;

    var parsedText = sanitizedText;
    if (sanitizedText.StartsWith("...", StringComparison.Ordinal))
    {
      startingEllipsis = "...";
      parsedText = sanitizedText.Substring(3);
    }

    var normalizedSourceLanguage =
        RuntimeLanguageHelper.NormalizeLanguage(
            resolvedSourceLanguage.PersistenceCode);
    var normalizedTargetLanguage =
        RuntimeLanguageHelper.NormalizeLanguage(targetLanguage);
    var resolvedTranslatorResolution = translatorResolution ??
                                       this.ResolveTranslator(surfaceGroup);
    if (this.IsKnownFailedTranslation(
            parsedText,
            normalizedSourceLanguage,
            normalizedTargetLanguage,
            resolvedTranslatorResolution.TranslationEngineId))
    {
      this.recordTranslationMetric?.Invoke(
          resolvedTranslatorResolution.TranslationEngineId,
          TranslationRequestMetricOutcome.ShortCircuited,
          TimeSpan.Zero,
          KnownFailureCacheReason,
          false);
      return new TranslationAcceptanceResult(sanitizedText, false, KnownFailureCacheReason);
    }

    var useDialogueContext = this.WillUseDialogueContext(
        dialogueContext,
        resolvedTranslatorResolution);
    this.LogDialogueContextSummary(
        useDialogueContext,
        dialogueContext,
        resolvedTranslatorResolution.TranslationEngineId,
        surfaceGroup,
        resolvedOriginContext);
    DialogueGlossaryTermProtector.ProtectionResult glossaryProtection;
    if (useDialogueContext && dialogueContext is { } capturedContext)
    {
      var entries = StructuredDialogueGlossaryStore.GetEntries(
          resolvedSourceLanguage.ProviderCode, targetLanguage, out var generation);
      glossaryProtection = DialogueGlossaryTermProtector.Protect(parsedText, entries, requestedSpeaker);
      dialogueContext = capturedContext with
      {
        Mode = resolvedTranslatorResolution.Mode,
        TranslateSpeaker = requestedSpeaker != null,
        Glossary = glossaryProtection.MatchedEntries,
        GlossarySourceText = glossaryProtection.Occurrences.Count > 0 ? parsedText : null,
        GlossaryGeneration = generation,
      };
    }
    else
    {
      glossaryProtection = DialogueGlossaryTermProtector.Protect(parsedText, null);
    }

    var providerInputText = glossaryProtection.ProtectedText;
    cancellationToken.ThrowIfCancellationRequested();
    var stopwatch = Stopwatch.StartNew();
    string? finalDialogueText;
    string? translatedSpeaker = null;
    try
    {
      if (useDialogueContext && resolvedTranslatorResolution.Translator is IDialogueContextAwareTranslator contextAwareTranslator)
      {
        var reply = await contextAwareTranslator.TranslateDialogueAsync(
            providerInputText, resolvedSourceLanguage.ProviderCode, targetLanguage, dialogueContext!.Value,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        finalDialogueText = reply?.TextTranslated;
        if (requestedSpeaker != null)
        {
          translatedSpeaker = reply?.SpeakerTranslated;
        }
      }
      else if (requestedSpeaker != null)
      {
        var reply = await this.TranslateNamedLineAsFieldsAsync(
            requestedSpeaker, providerInputText, resolvedSourceLanguage, targetLanguage,
            resolvedTranslatorResolution, cancellationToken).ConfigureAwait(false);
        finalDialogueText = reply?.TextTranslated;
        translatedSpeaker = reply?.SpeakerTranslated;
      }
      else
      {
        finalDialogueText = await resolvedTranslatorResolution.Translator.TranslateAsync(
            providerInputText, resolvedSourceLanguage.ProviderCode, targetLanguage)
            .WaitAsync(cancellationToken).ConfigureAwait(false);
      }
    }
    catch (GoogleV2NoTranslationException)
    {
      finalDialogueText = GoogleTranslator.V2NoTranslationMarker;
    }
    var acceptanceResult = this.AcceptDialogueGlossaryResultOrFallback(
        finalDialogueText,
        glossaryProtection,
        parsedText,
        sanitizedText,
        normalizedSourceLanguage,
        normalizedTargetLanguage,
        resolvedOriginContext,
        resolvedTranslatorResolution.TranslationEngineId,
        surfaceGroup);
    stopwatch.Stop();
    this.RecordTranslationMetric(
        acceptanceResult,
        stopwatch.Elapsed,
        useDialogueContext,
        resolvedTranslatorResolution.TranslationEngineId);
    finalDialogueText = acceptanceResult.Text;

    return acceptanceResult with
    {
      Speaker = acceptanceResult.Succeeded && TranslationResultGuard.IsPersistableTranslation(translatedSpeaker) &&
                !translatedSpeaker!.Contains(DialogueGlossaryTermProtector.BaseMarkerPrefix, StringComparison.Ordinal)
          ? translatedSpeaker.Trim()
          : null,
      Text = string.IsNullOrEmpty(startingEllipsis) ||
             string.Equals(finalDialogueText, sanitizedText, StringComparison.Ordinal)
          ? finalDialogueText
          : startingEllipsis + finalDialogueText,
    };
  }

  /// <summary>
  /// Accepts a translated result only when it is safe to treat as a real
  /// translation; otherwise records the failure and falls back to the
  /// sanitized source text.
  /// </summary>
  /// <param name="translatedText">The translated text candidate.</param>
  /// <param name="parsedText">The parsed source text sent to the translator.</param>
  /// <param name="sanitizedText">The sanitized source text shown on fallback.</param>
  /// <param name="normalizedSourceLanguage">The normalized source language code.</param>
  /// <param name="normalizedTargetLanguage">The normalized target language code.</param>
  /// <param name="resolvedOriginContext">The resolved origin context for diagnostics.</param>
  /// <returns>
  /// The accepted translated text plus the aggregated success or failure
  /// outcome used by runtime metrics.
  /// </returns>
  private TranslationAcceptanceResult AcceptTranslatedResultOrFallback(
      string? translatedText,
      string parsedText,
      string sanitizedText,
      string normalizedSourceLanguage,
      string normalizedTargetLanguage,
      string? resolvedOriginContext,
      int translationEngineId)
  {
    if (TranslationResultGuard.IsPersistableTranslation(translatedText))
    {
      return new TranslationAcceptanceResult(
          translatedText!,
          true,
          null);
    }

    if (TranslationFailureTextClassifier.TryClassify(
            translatedText,
            out var classification) &&
        classification != null)
    {
      this.reportTranslationFailure?.Invoke(
          translationEngineId,
          classification);
      if (TranslationPersistenceGuard.IsPersistentFailureReason(
              classification.FailureReason))
      {
        this.RecordFailedTranslation(
            parsedText,
            normalizedSourceLanguage,
            normalizedTargetLanguage,
            classification.FailureReason,
            resolvedOriginContext,
            translationEngineId);
      }
      else
      {
        this.RecordTransientFailedTranslation(
            parsedText,
            normalizedSourceLanguage,
            normalizedTargetLanguage,
            classification.FailureReason,
            translationEngineId);
      }

      return new TranslationAcceptanceResult(
          sanitizedText,
          false,
          classification.FailureReason);
    }

    var failureReason = string.IsNullOrWhiteSpace(translatedText)
        ? EmptyResultFailureReason
        : TranslationResultGuard.SyntheticErrorFailureReason;
    this.RecordFailedTranslation(
        parsedText,
        normalizedSourceLanguage,
        normalizedTargetLanguage,
        failureReason,
        resolvedOriginContext,
        translationEngineId);

    return new TranslationAcceptanceResult(
        sanitizedText,
        false,
        failureReason);
  }

  /// <summary>
  ///     Determines whether the active translator will actually consume the
  ///     supplied runtime-only short-lived dialogue context.
  /// </summary>
  /// <param name="dialogueContext">The optional dialogue context.</param>
  /// <returns>
  ///     <see langword="true" /> when the active translator supports dialogue
  ///     context; otherwise,
  ///     <see langword="false" />.
  /// </returns>
  internal bool WillUseDialogueContext(
      DialogueTranslationContext? dialogueContext,
      TranslationSurfaceGroup surfaceGroup = TranslationSurfaceGroup.Default)
  {
    return this.WillUseDialogueContext(
        dialogueContext,
        this.ResolveTranslator(surfaceGroup));
  }

  /// <summary>
  ///     Determines whether a captured translator resolution will use the
  ///     supplied runtime-only dialogue context.
  /// </summary>
  /// <param name="dialogueContext">The optional dialogue context.</param>
  /// <param name="translatorResolution">
  /// The translator resolution captured for the operation.
  /// </param>
  /// <returns>
  ///     <see langword="true" /> when the captured translator supports
  ///     dialogue context; otherwise,
  ///     <see langword="false" />.
  /// </returns>
  internal bool WillUseDialogueContext(
      DialogueTranslationContext? dialogueContext,
      TranslatorResolution translatorResolution)
  {
    return dialogueContext.HasValue &&
           translatorResolution.Translator is IDialogueContextAwareTranslator;
  }

  /// <summary>
  ///     Captures the exact engine and translator instance for an operation
  ///     that already owns a canonical engine identifier.
  /// </summary>
  /// <param name="translationEngineId">The engine identifier captured by the operation.</param>
  /// <param name="surfaceGroup">The operation's translation surface group.</param>
  /// <returns>The immutable translator resolution for the operation.</returns>
  internal TranslatorResolution CaptureTranslatorResolution(
      int translationEngineId,
      TranslationSurfaceGroup surfaceGroup)
  {
    if (this.runtimeConfig == null)
    {
      var testResolution = this.ResolveTranslator(surfaceGroup);
      return testResolution with { TranslationEngineId = translationEngineId };
    }

    var engine = (Echoglossian.TransEngines)translationEngineId;
    if (!Enum.IsDefined(engine) ||
        engine == Echoglossian.TransEngines.All)
    {
      return new TranslatorResolution(
          translationEngineId,
          new UnavailableTranslator());
    }

    this.DescribeMetricsEngineIfNeeded(engine);
    var translator = this.translatorsByEngine.GetOrAdd(
        translationEngineId,
        _ => this.CreateTranslatorSafely(engine));
    var resolution = new TranslatorResolution(translationEngineId, translator)
    {
      Mode = this.runtimeConfig.GetDialogueMode(translationEngineId),
    };
    if (surfaceGroup == TranslationSurfaceGroup.Dialogue &&
        engine == Echoglossian.TransEngines.Google &&
        LlmSurfaceGroupRoutingPolicy.TryResolveGoogleReviewer(this.runtimeConfig, out var reviewer))
    {
      resolution = resolution with
      {
        Mode = this.runtimeConfig.GetDialogueMode((int)reviewer),
        Reviewer = this.translatorsByEngine.GetOrAdd(
            (int)reviewer, _ => this.CreateTranslatorSafely(reviewer)) as IDialogueContextAwareTranslator,
      };
    }

    return resolution;
  }

  /// <summary>
  ///     Resolves the effective translation engine identifier for one surface
  ///     group under the active routing policy.
  /// </summary>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <returns>The effective translation engine identifier.</returns>
  public int GetEffectiveTranslationEngineId(
      TranslationSurfaceGroup surfaceGroup = TranslationSurfaceGroup.Default)
  {
    return this.ResolveTranslator(surfaceGroup).TranslationEngineId;
  }

  /// <summary>
  /// Determines whether the current selected language depends on missing
  /// downloaded font assets and should therefore bypass translation work until
  /// those assets are available.
  /// </summary>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="originContext">The resolved surface or caller context.</param>
  /// <returns>
  /// <c>true</c> when translation should be bypassed because required language
  /// assets are missing; otherwise, <c>false</c>.
  /// </returns>
  private bool ShouldBypassTranslationDueToMissingLanguageAssets(
      TranslationSurfaceGroup surfaceGroup,
      string? originContext)
  {
    if (!AssetsManager.HasMissingRequiredAssets(SelectedLanguage))
    {
      return false;
    }

    this.debugLog?.Invoke(
        $"[{GetSurfaceScope(surfaceGroup, originContext)}] TranslationService: bypassing translation because the selected language requires missing downloaded font assets.");
    return true;
  }

  /// <summary>
  ///     Writes a translation request diagnostic with the best known surface
  ///     or element identity rendered as a square-bracketed scope.
  /// </summary>
  /// <param name="operation">The translation-service operation name.</param>
  /// <param name="text">The source text requested for translation.</param>
  /// <param name="sourceLanguage">The requested provider source code.</param>
  /// <param name="targetLanguage">The requested target language code.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="originContext">The resolved surface or caller context.</param>
  private void LogTranslationRequest(
      string operation,
      string text,
      string sourceLanguage,
      string targetLanguage,
      TranslationSurfaceGroup surfaceGroup,
      string? originContext)
  {
    if (this.debugLog == null)
    {
      return;
    }

    var message =
        $"TranslationService: {operation} called with textLength={text?.Length ?? 0}, sourceLanguage: {sourceLanguage}, targetLanguage: {targetLanguage}, surfaceGroup: {surfaceGroup}";
    var surfaceScope = GetSurfaceScope(surfaceGroup, originContext);
    this.debugLog($"[{surfaceScope}] {message}");
  }

  /// <summary>
  ///     Accepts one dialogue translation result after restoring any protected
  ///     glossary markers; otherwise records a transient glossary failure and
  ///     falls back to the sanitized source text.
  /// </summary>
  /// <param name="translatedText">The translated text candidate.</param>
  /// <param name="glossaryProtection">The protected glossary request state.</param>
  /// <param name="parsedText">The parsed source text sent to the translator.</param>
  /// <param name="sanitizedText">The sanitized source text shown on fallback.</param>
  /// <param name="normalizedSourceLanguage">The normalized source language code.</param>
  /// <param name="normalizedTargetLanguage">The normalized target language code.</param>
  /// <param name="resolvedOriginContext">The resolved origin context for diagnostics.</param>
  /// <param name="translationEngineId">The effective translation engine identifier.</param>
  /// <param name="surfaceGroup">The translation surface group.</param>
  /// <returns>The accepted translation result or the sanitized fallback.</returns>
  private TranslationAcceptanceResult AcceptDialogueGlossaryResultOrFallback(
      string? translatedText,
      DialogueGlossaryTermProtector.ProtectionResult glossaryProtection,
      string parsedText,
      string sanitizedText,
      string normalizedSourceLanguage,
      string normalizedTargetLanguage,
      string? resolvedOriginContext,
      int translationEngineId,
      TranslationSurfaceGroup surfaceGroup)
  {
    // An unsuccessful provider response is not expected to echo protected terms.
    if (string.IsNullOrWhiteSpace(translatedText) ||
        (glossaryProtection.Occurrences.Count > 0 && !TranslationResultGuard.IsPersistableTranslation(translatedText)) ||
        (glossaryProtection.Occurrences.Count == 0 && surfaceGroup != TranslationSurfaceGroup.Dialogue))
    {
      return this.AcceptTranslatedResultOrFallback(
          translatedText,
          parsedText,
          sanitizedText,
          normalizedSourceLanguage,
          normalizedTargetLanguage,
          resolvedOriginContext,
          translationEngineId);
    }

    var restoreResult = DialogueGlossaryTermProtector.TryRestore(
        translatedText,
        glossaryProtection);
    if (restoreResult.Succeeded)
    {
      return this.AcceptTranslatedResultOrFallback(
          restoreResult.RestoredText,
          parsedText,
          sanitizedText,
          normalizedSourceLanguage,
          normalizedTargetLanguage,
          resolvedOriginContext,
          translationEngineId);
    }

    this.debugLog?.Invoke(
        $"[{GetSurfaceScope(surfaceGroup, resolvedOriginContext)}] TranslationService: dialogue glossary restore failed - reason={restoreResult.FailureReason}");
    if (!string.IsNullOrWhiteSpace(restoreResult.FailureReason))
    {
      this.RecordTransientFailedTranslation(
          parsedText,
          normalizedSourceLanguage,
          normalizedTargetLanguage,
          restoreResult.FailureReason,
          translationEngineId);
    }

    return new TranslationAcceptanceResult(
        sanitizedText,
        false,
        restoreResult.FailureReason);
  }

  /// <summary>
  ///     Writes a non-sensitive dialogue-context summary when the current
  ///     request will actually use the captured dialogue contract.
  /// </summary>
  /// <param name="useDialogueContext">Whether the translator will consume the dialogue context.</param>
  /// <param name="dialogueContext">The optional captured dialogue context.</param>
  /// <param name="translationEngineId">The effective translation engine id.</param>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="originContext">The resolved origin context.</param>
  private void LogDialogueContextSummary(
      bool useDialogueContext,
      DialogueTranslationContext? dialogueContext,
      int translationEngineId,
      TranslationSurfaceGroup surfaceGroup,
      string? originContext)
  {
    if (this.debugLog == null ||
        !useDialogueContext ||
        !dialogueContext.HasValue)
    {
      return;
    }

    var surfaceScope = GetSurfaceScope(surfaceGroup, originContext);
    var summary = DialogueContextPromptHelper.SummarizeDialogueContextForDiagnostics(
        dialogueContext.Value);
    this.debugLog(
        $"[{surfaceScope}] TranslationService: dialogue context summary - engineId={translationEngineId}, {summary}");
  }

  /// <summary>
  ///     Resolves the square-bracketed diagnostic scope for one translation
  ///     request.
  /// </summary>
  /// <param name="surfaceGroup">The coarse translation surface group.</param>
  /// <param name="originContext">The resolved surface or caller context.</param>
  /// <returns>The best available diagnostic scope.</returns>
  private static string GetSurfaceScope(
      TranslationSurfaceGroup surfaceGroup,
      string? originContext)
  {
    return string.IsNullOrWhiteSpace(originContext)
        ? surfaceGroup.ToString()
        : originContext;
  }

  /// <summary>
  /// Determines whether the specified text should be translated and returns a sanitized version of the text.
  /// </summary>
  /// <param name="text">The text to be checked and potentially sanitized for translation.</param>
  /// <returns>A tuple containing the sanitized text and a boolean indicating whether the text should be translated. The
  /// sanitized text is an empty string if the input text is null or empty, or if the sanitized result is equivalent to
  /// specific non-translatable patterns. The boolean is <see langword="true"/> if the text should be translated;
  /// otherwise, <see langword="false"/>.</returns>
  private (string SanitizedText, bool ShouldTranslate) CheckTextToTranslate(
      string text)
  {
    if (string.IsNullOrEmpty(text))
    {
      return (string.Empty, false);
    }

    var sanitizedString = this.sanitizeText(text);
    if (string.IsNullOrEmpty(sanitizedString))
    {
      return (string.Empty, false);
    }

    if (sanitizedString == "...")
    {
      return (sanitizedString, false);
    }

    if (sanitizedString == "???")
    {
      return (sanitizedString, false);
    }

    return (sanitizedString, true);
  }

  /// <summary>
  ///     Resolves the persistence and provider identities for one request.
  /// </summary>
  /// <param name="requestedSourceCode">The source code requested by the caller.</param>
  /// <param name="capturedSourceLanguage">The optional operation-captured source.</param>
  /// <param name="sourceLanguage">The validated source contract.</param>
  /// <returns><see langword="true" /> when the source contract is complete.</returns>
  private bool TryResolveRequestSourceLanguage(
      string requestedSourceCode,
      SourceClientLanguage? capturedSourceLanguage,
      out SourceClientLanguage sourceLanguage)
  {
    SourceClientLanguage? resolved;
    if (capturedSourceLanguage.HasValue)
    {
      if (!IsKnownCapturedSourceLanguage(capturedSourceLanguage.Value))
      {
        sourceLanguage = default;
        return false;
      }

      resolved = capturedSourceLanguage;
    }
    else
    {
      resolved = this.sourceLanguageResolver(requestedSourceCode);
    }

    if (!resolved.HasValue ||
        string.IsNullOrWhiteSpace(resolved.Value.PersistenceCode) ||
        string.IsNullOrWhiteSpace(resolved.Value.ProviderCode) ||
        (!RuntimeLanguageHelper.LanguagesMatch(
             resolved.Value.ProviderCode,
             requestedSourceCode) &&
         !RuntimeLanguageHelper.LanguagesMatch(
             resolved.Value.PersistenceCode,
             requestedSourceCode)))
    {
      sourceLanguage = default;
      return false;
    }

    sourceLanguage = resolved.Value with
    {
      PersistenceCode = RuntimeLanguageHelper.NormalizeLanguage(
          resolved.Value.PersistenceCode),
    };
    return !string.IsNullOrWhiteSpace(sourceLanguage.PersistenceCode);
  }

  /// <summary>
  ///     Verifies that a captured source contract matches one host-defined
  ///     client language without consulting mutable current-client state.
  /// </summary>
  /// <param name="sourceLanguage">The captured source contract.</param>
  /// <returns><see langword="true" /> when the contract is known and consistent.</returns>
  internal static bool IsKnownCapturedSourceLanguage(
      SourceClientLanguage sourceLanguage)
  {
    for (var rawLanguage = 0; rawLanguage <= 7; rawLanguage++)
    {
      if (CapturedSourceMatchesClientLanguage(
              (ClientLanguage)rawLanguage,
              sourceLanguage))
      {
        return true;
      }
    }

    foreach (var clientLanguage in Enum.GetValues<ClientLanguage>())
    {
      if ((int)clientLanguage > 7 &&
          CapturedSourceMatchesClientLanguage(
              clientLanguage,
              sourceLanguage))
      {
        return true;
      }
    }

    return false;
  }

  /// <summary>
  ///     Compares one captured source contract with a raw client-language
  ///     identity supported by the runtime helper.
  /// </summary>
  /// <param name="clientLanguage">The raw client-language identity.</param>
  /// <param name="sourceLanguage">The captured source contract.</param>
  /// <returns><see langword="true" /> when both identities match.</returns>
  private static bool CapturedSourceMatchesClientLanguage(
      ClientLanguage clientLanguage,
      SourceClientLanguage sourceLanguage)
  {
    return RuntimeLanguageHelper.TryResolveSourceLanguage(
               clientLanguage,
               out var knownSourceLanguage) &&
           RuntimeLanguageHelper.LanguagesMatch(
               knownSourceLanguage.PersistenceCode,
               sourceLanguage.PersistenceCode) &&
           RuntimeLanguageHelper.LanguagesMatch(
               knownSourceLanguage.ProviderCode,
               sourceLanguage.ProviderCode);
  }

  /// <summary>
  ///     Resolves a legacy provider-code request against the active client
  ///     source so failure identity remains canonical in production.
  /// </summary>
  /// <param name="requestedSourceCode">The requested provider or persistence code.</param>
  /// <returns>The resolved source contract, or <see langword="null" />.</returns>
  private static SourceClientLanguage? ResolveCurrentSourceLanguage(
      string requestedSourceCode)
  {
    if (!RuntimeLanguageHelper.TryResolveCurrentSourceLanguage(
            out var sourceLanguage) ||
        (!RuntimeLanguageHelper.LanguagesMatch(
             sourceLanguage.ProviderCode,
             requestedSourceCode) &&
         !RuntimeLanguageHelper.LanguagesMatch(
             sourceLanguage.PersistenceCode,
             requestedSourceCode)))
    {
      return null;
    }

    return sourceLanguage;
  }

  /// <summary>
  ///     Preserves the explicit string-based source behavior for isolated
  ///     translation-service tests.
  /// </summary>
  /// <param name="requestedSourceCode">The requested source code.</param>
  /// <returns>The test source contract, or <see langword="null" />.</returns>
  private static SourceClientLanguage? ResolveExplicitSourceLanguage(
      string requestedSourceCode)
  {
    var persistenceCode =
        RuntimeLanguageHelper.NormalizeLanguage(requestedSourceCode);
    return string.IsNullOrWhiteSpace(persistenceCode)
        ? null
        : new SourceClientLanguage(
            persistenceCode,
            requestedSourceCode);
  }

  /// <summary>
  ///     Determines whether the given exact translation request is already
  ///     known to fail for the current engine and language pair.
  /// </summary>
  /// <param name="sourceText">The exact sanitized source text.</param>
  /// <param name="sourceLanguage">The normalized source language code.</param>
  /// <param name="targetLanguage">The normalized target language code.</param>
  /// <returns>
  ///     <see langword="true" /> when the request should be skipped because it
  ///     is already cached as a known failure; otherwise <see langword="false" />.
  /// </returns>
  private bool IsKnownFailedTranslation(
      string sourceText,
      string sourceLanguage,
      string targetLanguage,
      int translationEngineId)
  {
    if (translationEngineId < 0 ||
        string.IsNullOrWhiteSpace(sourceText))
    {
      return false;
    }

    if (TranslationBrokerRateLimitRetryContext.IsActive)
    {
      if (this.isKnownPersistentFailedTranslation is not null)
      {
        return this.isKnownPersistentFailedTranslation(sourceText, sourceLanguage, targetLanguage, translationEngineId);
      }

      return TranslationFailureCacheManager.ContainsPersistent(
          sourceText,
          sourceLanguage,
          targetLanguage,
          translationEngineId);
    }

    if (this.isKnownFailedTranslation == null)
    {
      return false;
    }

    return this.isKnownFailedTranslation(
        sourceText,
        sourceLanguage,
        targetLanguage,
        translationEngineId);
  }

  /// <summary>Checks the exact failure cache before admitting a field to the background broker.</summary>
  /// <param name="text">The original field text.</param>
  /// <param name="scope">The captured source, target and engine.</param>
  /// <returns>True when the service would reject this field against the active failure cache.</returns>
  internal bool HasCachedFieldFailure(string text, TranslationReuseScope scope)
  {
    var (sanitizedText, shouldTranslate) = this.CheckTextToTranslate(text);
    return shouldTranslate &&
           scope.TranslationEngine is { } engine &&
           this.IsKnownFailedTranslation(
               sanitizedText.StartsWith("...", StringComparison.Ordinal) ? sanitizedText[3..] : sanitizedText,
               RuntimeLanguageHelper.NormalizeLanguage(scope.SourceLanguageCode),
               RuntimeLanguageHelper.NormalizeLanguage(scope.TargetLanguageCode),
               engine);
  }

  /// <summary>Filters version-specific negative records for the active Google implementation.</summary>
  private static bool IsFailureApplicableToGoogleVariant(TranslationFailure row, Config config)
  {
    return !string.Equals(row.FailureReason, "google-v2-no-translation", StringComparison.Ordinal) ||
           row.TranslationEngine != (int)Echoglossian.TransEngines.Google ||
           config.GoogleTranslateVersion == 2;
  }

  /// <summary>
  ///     Records one exact translation request as a known failure for the
  ///     current engine and language pair.
  /// </summary>
  /// <param name="sourceText">The exact sanitized source text.</param>
  /// <param name="sourceLanguage">The normalized source language code.</param>
  /// <param name="targetLanguage">The normalized target language code.</param>
  /// <param name="originContext">The origin context associated with the request.</param>
  private void RecordFailedTranslation(
      string sourceText,
      string sourceLanguage,
      string targetLanguage,
      string failureReason,
      string? originContext,
      int translationEngineId)
  {
    if (translationEngineId < 0 ||
        this.recordFailedTranslation == null ||
        string.IsNullOrWhiteSpace(sourceText))
    {
      return;
    }

    this.recordFailedTranslation(
        sourceText,
        sourceLanguage,
        targetLanguage,
        translationEngineId,
        failureReason,
        originContext);
  }

  /// <summary>
  ///     Records one exact translation request as a transient runtime-only
  ///     failure for the current engine and language pair.
  /// </summary>
  /// <param name="sourceText">The exact sanitized source text.</param>
  /// <param name="sourceLanguage">The normalized source language code.</param>
  /// <param name="targetLanguage">The normalized target language code.</param>
  /// <param name="failureReason">The normalized failure reason.</param>
  private void RecordTransientFailedTranslation(
      string sourceText,
      string sourceLanguage,
      string targetLanguage,
      string failureReason,
      int translationEngineId)
  {
    if (translationEngineId < 0 ||
        this.recordTransientFailedTranslation == null ||
        string.IsNullOrWhiteSpace(sourceText) ||
        string.IsNullOrWhiteSpace(failureReason))
    {
      return;
    }

    this.recordTransientFailedTranslation(
        sourceText,
        sourceLanguage,
        targetLanguage,
        translationEngineId,
        failureReason,
        TransientFailureTtl);
  }

  /// <summary>
  ///     Records one aggregated translation-service metrics outcome.
  /// </summary>
  /// <param name="acceptanceResult">The accepted translation outcome.</param>
  /// <param name="elapsed">The elapsed live translation latency.</param>
  /// <param name="usedDialogueContext">
  /// Whether the live request consumed runtime-only short-lived dialogue context.
  /// </param>
  private void RecordTranslationMetric(
      TranslationAcceptanceResult acceptanceResult,
      TimeSpan elapsed,
      bool usedDialogueContext,
      int translationEngineId)
  {
    this.recordTranslationMetric?.Invoke(
        translationEngineId,
        acceptanceResult.Succeeded
            ? TranslationRequestMetricOutcome.Success
            : TranslationRequestMetricOutcome.Failure,
        elapsed,
        acceptanceResult.FailureReason,
        usedDialogueContext);
  }

  /// <summary>
  ///     Resolves the provider label shown by the translator metrics debugger.
  /// </summary>
  /// <param name="engine">The configured translation engine.</param>
  /// <returns>The provider family label.</returns>
  private static string ResolveMetricsProviderName(
      Echoglossian.TransEngines engine,
      Config config)
  {
    return engine switch
    {
      Echoglossian.TransEngines.ChatGPT =>
          OpenAiProviderVariantHelper.ResolveActiveSettings(config).ProviderName,
      Echoglossian.TransEngines.Claude => "Anthropic",
      Echoglossian.TransEngines.DeepSeek => "DeepSeek",
      Echoglossian.TransEngines.Gemini => "Google Gemini",
      Echoglossian.TransEngines.OpenRouter => "OpenRouter",
      Echoglossian.TransEngines.LmStudio => "LM Studio",
      Echoglossian.TransEngines.Ollama => "Ollama",
      _ => engine.ToString(),
    };
  }

  /// <summary>
  ///     Resolves the configured model label shown by the translator metrics
  ///     debugger.
  /// </summary>
  /// <param name="engine">The configured translation engine.</param>
  /// <param name="config">The active plugin configuration.</param>
  /// <returns>The configured model label, or <see langword="null" /> when not applicable.</returns>
  private static string? ResolveMetricsModelName(
      Echoglossian.TransEngines engine,
      Config config)
  {
    return engine switch
    {
      Echoglossian.TransEngines.ChatGPT =>
          OpenAiProviderVariantHelper.ResolveActiveSettings(config).Model,
      Echoglossian.TransEngines.Claude => config.ClaudeModel,
      Echoglossian.TransEngines.DeepSeek => config.DeepSeekModel,
      Echoglossian.TransEngines.Gemini => string.IsNullOrWhiteSpace(config.GeminiModelId)
          ? config.GeminiModel
          : config.GeminiModelId,
      Echoglossian.TransEngines.OpenRouter => config.OpenRouterModel,
      Echoglossian.TransEngines.LmStudio => config.LmStudioModel,
      Echoglossian.TransEngines.Ollama => config.OllamaModel,
      Echoglossian.TransEngines.Amazon => config.AwsTranslateModel,
      Echoglossian.TransEngines.Microsoft => config.MicrosoftTranslatorModel,
      _ => null,
    };
  }

  /// <summary>
  ///     Resolves the origin context that should be persisted for one failed
  ///     translation request.
  /// </summary>
  /// <param name="originContext">The explicit origin context, if any.</param>
  /// <param name="callerMemberName">The caller member name.</param>
  /// <param name="callerFilePath">The caller file path.</param>
  /// <returns>The best available origin context string.</returns>
  private static string? ResolveOriginContext(
      string? originContext,
      string callerMemberName,
      string callerFilePath)
  {
    if (!string.IsNullOrWhiteSpace(originContext))
    {
      return originContext;
    }

    var callerFileName = Path.GetFileNameWithoutExtension(callerFilePath);
    if (string.IsNullOrWhiteSpace(callerFileName) &&
        string.IsNullOrWhiteSpace(callerMemberName))
    {
      return null;
    }

    if (string.IsNullOrWhiteSpace(callerFileName))
    {
      return callerMemberName;
    }

    if (string.IsNullOrWhiteSpace(callerMemberName))
    {
      return callerFileName;
    }

    return $"{callerFileName}.{callerMemberName}";
  }

  private readonly record struct TranslationAcceptanceResult(
      string Text,
      bool Succeeded,
      string? FailureReason,
      string? Speaker = null);

  /// <summary>
  ///     Resolves the effective translator and engine id for one request.
  /// </summary>
  /// <param name="surfaceGroup">The incoming translation surface group.</param>
  /// <returns>The translator resolution for the request.</returns>
  private TranslatorResolution ResolveTranslator(TranslationSurfaceGroup surfaceGroup)
  {
    return this.translatorResolver(surfaceGroup);
  }

  /// <summary>
  ///     Resolves the configured translator path for one surface group using
  ///     the active routing policy.
  /// </summary>
  /// <param name="surfaceGroup">The incoming translation surface group.</param>
  /// <returns>The translator resolution for the request.</returns>
  private TranslatorResolution ResolveConfiguredTranslator(
      TranslationSurfaceGroup surfaceGroup)
  {
    if (this.runtimeConfig == null)
    {
      return new TranslatorResolution(
          this.translationEngineId,
          new UnavailableTranslator());
    }

    var resolvedEngine =
        LlmSurfaceGroupRoutingPolicy.ResolveEngine(
            this.runtimeConfig,
            surfaceGroup);
    return this.CaptureTranslatorResolution((int)resolvedEngine, surfaceGroup);
  }

  /// <summary>
  ///     Describes the specified engine to the translator metrics collector one
  ///     time per runtime translation service instance.
  /// </summary>
  /// <param name="engine">The engine to describe.</param>
  private void DescribeMetricsEngineIfNeeded(Echoglossian.TransEngines engine)
  {
    if (this.runtimeConfig == null)
    {
      return;
    }

    var engineId = (int)engine;
    if (!this.describedMetricEngines.TryAdd(engineId, 0))
    {
      return;
    }

    TranslatorMetricsCollector.DescribeEngine(
        engineId,
        ResolveMetricsProviderName(engine, this.runtimeConfig),
        ResolveMetricsModelName(engine, this.runtimeConfig));
  }

  /// <summary>
  ///     Creates one translator instance for the specified engine while
  ///     keeping the shared service alive if one engine constructor fails.
  /// </summary>
  /// <param name="engine">The engine to instantiate.</param>
  /// <returns>The created translator, or a safe unavailable translator.</returns>
  private ITranslator CreateTranslatorSafely(Echoglossian.TransEngines engine)
  {
    if (this.runtimeConfig == null || this.runtimePluginLog == null)
    {
      return new UnavailableTranslator();
    }

    try
    {
      return TranslatorFactory.Create(
          engine,
          this.runtimeConfig,
          this.runtimePluginLog);
    }
    catch (Exception ex)
    {
      PluginRuntimeLog.Error(
          $"Failed to initialize translator for engine {engine}: {LlmProviderFailure.Describe(ex)}");
      return new UnavailableTranslator();
    }
  }

  /// <summary>
  ///     Waits for the DB-first runtime projections that govern provider
  ///     eligibility and known persistent failures.
  /// </summary>
  /// <param name="cancellationToken">The token that cancels the wait.</param>
  /// <returns>A task completed when both committed projections are available.</returns>
  private async Task WaitForRuntimePersistencePreloadAsync(
      CancellationToken cancellationToken)
  {
    if (!this.waitForRuntimePersistencePreload)
    {
      return;
    }

    await Task.WhenAll(
            TranslationFailurePersistenceRuntime.WaitUntilPreloadedAsync(
                cancellationToken),
            LlmCapabilityPersistenceRuntime.WaitUntilPreloadedAsync(
                cancellationToken))
        .ConfigureAwait(false);
  }

  /// <summary>
  ///     Determines whether the synchronous compatibility path may use the
  ///     DB-first runtime projections without blocking its caller.
  /// </summary>
  /// <returns>
  ///     <see langword="true" /> when no plugin runtime is registered or both
  ///     committed projections are ready; otherwise <see langword="false" />.
  /// </returns>
  private bool AreRuntimePersistencePreloadsReady()
  {
    return !this.waitForRuntimePersistencePreload ||
           (TranslationFailurePersistenceRuntime.IsPreloadReady &&
            LlmCapabilityPersistenceRuntime.IsPreloadReady);
  }

  /// <summary>
  ///     Holds the per-request effective engine and translator selected by the
  ///     routing policy.
  /// </summary>
  /// <param name="TranslationEngineId">The effective translation engine identifier.</param>
  /// <param name="Translator">The effective translator instance.</param>
  internal readonly record struct TranslatorResolution(
      int TranslationEngineId,
      ITranslator Translator)
  {
    /// <summary>Gets the response format of the LLM handling this operation.</summary>
    internal StructuredDialogueMode Mode { get; init; }

    /// <summary>Gets the optional reviewer selected for live Google drafts.</summary>
    internal IDialogueContextAwareTranslator? Reviewer { get; init; }
  }
}

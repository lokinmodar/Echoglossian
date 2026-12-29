// <copyright file="GeminiTranslator.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Translators.Helpers;
using Echoglossian.PluginUI.Helpers;
using Echoglossian.Translators.Capabilities;
using Google.GenAI;
using Google.GenAI.Types;

namespace Echoglossian.Translators;

/// <summary>Translates text and structured dialogue using the Gemini Developer API.</summary>
public class GeminiTranslator : ITranslator, IDialogueContextAwareTranslator
{
    private readonly Client? client;
    private readonly string model;
    private readonly IPluginLog pluginLog;
    private readonly string promptTemplate;
    private readonly LlmCapabilityScope capabilityScope;
    private readonly string? reasoningEffort;
    private readonly float temperature = 0.1f;
    private readonly ConcurrentTranslationRequestCache<StructuredDialogueTranslationResponse?> translationCache = new();

    /// <summary>Creates a translator for the configured Gemini model.</summary>
    public GeminiTranslator(IPluginLog pluginLog, Config config)
        : this(pluginLog, config, null)
    {
    }

    /// <summary>Creates a translator with optional SDK transport options.</summary>
    internal GeminiTranslator(IPluginLog pluginLog, Config config, ClientOptions? clientOptions)
    {
        this.model = config.GeminiModel ?? "gemini-2.5-flash";
        this.capabilityScope = LlmCapabilityPolicyService.CreateScope(
            Echoglossian.TransEngines.Gemini,
            "Gemini",
            "https://generativelanguage.googleapis.com",
            this.model);
        this.reasoningEffort = config.GetReasoningEffort(this.capabilityScope);
        this.temperature = config.GeminiTemperature;
        this.promptTemplate = string.IsNullOrWhiteSpace(config.GeminiPrompt)
            ? PromptTemplateManager.GetDefaultPrompt(Echoglossian.PromptType.Gemini)
            : config.GeminiPrompt;
        this.pluginLog = pluginLog;

        if (string.IsNullOrWhiteSpace(config.GeminiTranslatorApiKey))
        {
            PluginRuntimeLog.Warning(
                this.pluginLog,
                Resources.APIKeyIsEmptyOrInvalidGeminiTranslationWillNotBeAvailable);
            return;
        }

        this.client = new Client(
            enterprise: false,
            apiKey: config.GeminiTranslatorApiKey,
            httpOptions: new HttpOptions
            {
                BaseUrl = this.capabilityScope.EndpointScope,
                ApiVersion = "v1beta",
                RetryOptions = new HttpRetryOptions { Attempts = 1 },
            },
            clientOptions: clientOptions);
    }

    /// <inheritdoc />
    public string Translate(
        string text,
        string sourceLanguage,
        string targetLanguage)
    {
        return this.TranslateAsync(text, sourceLanguage, targetLanguage)
            .GetAwaiter().GetResult() ?? string.Empty;
    }

    /// <inheritdoc />
    public async Task<string?> TranslateAsync(string text, string sourceLanguage, string targetLanguage)
    {
        var response = await this.TranslateCachedAsync(text, sourceLanguage, targetLanguage, null).ConfigureAwait(false);
        return response?.TextTranslated;
    }

    /// <inheritdoc/>
    public async Task<string?> TranslateAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext dialogueContext)
    {
        var response = await this.TranslateDialogueAsync(text, sourceLanguage, targetLanguage, dialogueContext).ConfigureAwait(false);
        return response?.TextTranslated;
    }

    /// <inheritdoc/>
    public Task<StructuredDialogueTranslationResponse?> TranslateDialogueAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext dialogueContext,
        CancellationToken cancellationToken = default)
    {
        return this.TranslateCachedAsync(text, sourceLanguage, targetLanguage,
            DialogueContextPromptHelper.HasUsableDialogueContext(dialogueContext) ? dialogueContext : null,
            cancellationToken);
    }

    /// <summary>Shares the complete result for equivalent requests, including the translated speaker when available.</summary>
    private async Task<StructuredDialogueTranslationResponse?> TranslateCachedAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext? dialogueContext,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (this.client is null)
        {
            return new StructuredDialogueTranslationResponse(string.Empty, Resources.GeminiTranslationUnavailablePleaseCheckYourAPIKey);
        }

        var cacheKey = dialogueContext is { } context
            ? DialogueContextPromptHelper.BuildDialogueContextCacheKey(text, sourceLanguage, targetLanguage, context)
            : $"{text}_{sourceLanguage}_{targetLanguage}";
        if (this.translationCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        return await this.translationCache.GetOrAddAsync(cacheKey, async requestToken =>
        {
            var response = await this.TranslateCoreAsync(
                text, sourceLanguage, targetLanguage, dialogueContext, requestToken).ConfigureAwait(false);
            requestToken.ThrowIfCancellationRequested();
            if (response is { } result && (dialogueContext?.CanCache(text, result.TextTranslated) ??
                TranslationResultGuard.IsPersistableTranslation(result.TextTranslated)))
            {
                this.translationCache.Remember(cacheKey, result);
            }

            return response;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    ///     Performs the actual Gemini translation request for one cache key.
    /// </summary>
    /// <param name="text">The text to translate.</param>
    /// <param name="sourceLanguage">The source language of the text.</param>
    /// <param name="targetLanguage">The target language for the translation.</param>
    /// <param name="dialogueContext">The optional captured dialogue context.</param>
    /// <param name="cancellationToken">Cancels the request when no callers remain.</param>
    /// <returns>The translated fields or a text-only error placeholder.</returns>
    private async Task<StructuredDialogueTranslationResponse?> TranslateCoreAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext? dialogueContext,
        CancellationToken cancellationToken)
    {
        try
        {
            if (dialogueContext is { Mode: not StructuredDialogueMode.PlainText } context)
            {
                var structuredTranslation = await this.TryTranslateStructuredDialogueAsync(
                    text,
                    sourceLanguage,
                    targetLanguage,
                    context,
                    cancellationToken).ConfigureAwait(false);
                if (structuredTranslation.HasValue || context.Mode == StructuredDialogueMode.Structured)
                {
                    return structuredTranslation;
                }
            }

            var prompt = this.BuildPrompt(text, sourceLanguage, targetLanguage, dialogueContext);
            var response = await this.GenerateAsync(
                prompt, this.CreateGenerationConfig(out _), cancellationToken).ConfigureAwait(false);
            var translatedText = ReadVisibleText(response).Trim();
            if (string.IsNullOrEmpty(translatedText))
            {
                PluginRuntimeLog.Error(this.pluginLog, "Gemini API returned an empty translated text.");
                return new StructuredDialogueTranslationResponse(string.Empty, $"[{Resources.TranslationError} Gemini API returned an empty translated text.]");
            }

            return PlainDialogueResponseHelper.Parse(translatedText, dialogueContext, fixText: true);
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return LlmProviderFailure.Report(this.pluginLog, "Gemini", ex);
        }
    }

    /// <summary>
    ///     Requests and validates a structured Gemini dialogue translation.
    /// </summary>
    /// <param name="text">The visible source text.</param>
    /// <param name="sourceLanguage">The source language.</param>
    /// <param name="targetLanguage">The target language.</param>
    /// <param name="dialogueContext">The runtime-only dialogue context.</param>
    /// <param name="cancellationToken">Cancels the request when no callers remain.</param>
    /// <returns>
    ///     The translated fields or a terminal error. Only Auto may retry
    ///     in plain text when this method returns <see langword="null" />.
    /// </returns>
    private async Task<StructuredDialogueTranslationResponse?> TryTranslateStructuredDialogueAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext dialogueContext,
        CancellationToken cancellationToken)
    {
        if (StructuredDialogueCapabilityHelper.GetPreferredCapability(
                Echoglossian.TransEngines.Gemini) != StructuredDialogueProviderCapability.JsonSchema)
        {
            return null;
        }

        var glossaryEntries = dialogueContext.Glossary ?? StructuredDialogueGlossaryStore.GetEntries(
            sourceLanguage,
            targetLanguage);
        var usedGlossary = glossaryEntries.Count > 0;
        var route = $"v1beta/models/{this.model}:generateContent";
        IReadOnlyList<string> capabilityDecisionTokens = [];
        try
        {
            var normalizedText = FixText(text);
            var structuredRequest =
                StructuredDialogueTranslationRequestBuilder.Build(
                    normalizedText,
                    sourceLanguage,
                    targetLanguage,
                    TranslationSurfaceGroup.Dialogue,
                    dialogueContext,
                    glossaryEntries);
            var basePrompt = StructuredDialogueOpenAiToolHelper.RenderBasePrompt(this.promptTemplate, structuredRequest);
            var structuredPrompt =
                $"{basePrompt}\n\n" +
                "Return only a JSON object that matches the provided response schema. " +
                "Do not answer with prose, markdown, or code fences.\n\n" +
                "Structured dialogue request JSON:\n" +
                StructuredDialogueOpenAiToolHelper.SerializeRequestPayload(
                    structuredRequest);
            var generationConfig = this.CreateGenerationConfig(out var temperatureDecision);
            generationConfig = generationConfig with
            {
                ResponseMimeType = "application/json",
                ResponseJsonSchema = StructuredDialogueOpenAiCompatiblePayloadHelper.BuildFunctionParametersJsonElement(),
            };
            capabilityDecisionTokens =
            [
                StructuredDialogueCapabilityDecisionLogFormatter.Format(
                    LlmCapabilityParameterName.Temperature,
                    temperatureDecision,
                    generationConfig.Temperature.HasValue
                        ? StructuredDialogueCapabilityEmissionMode.SentConfigured
                        : temperatureDecision.OmitWhenDefaultOnly
                            ? StructuredDialogueCapabilityEmissionMode.OmittedDefaultOnly
                            : temperatureDecision.SupportState == LlmCapabilitySupportState.Unsupported
                                ? StructuredDialogueCapabilityEmissionMode.OmittedUnsupported
                                : StructuredDialogueCapabilityEmissionMode.OmittedUnknown),
            ];
            PluginRuntimeLog.Debug(
                this.pluginLog,
                StructuredDialogueDiagnosticsHelper.FormatStructuredStartMessage(
                    this.capabilityScope,
                    route,
                    StructuredDialogueProviderCapability.JsonSchema,
                    dialogueContext.SessionNamespace,
                    dialogueContext.PriorTurns.Count,
                    glossaryEntries.Count,
                    !string.IsNullOrWhiteSpace(dialogueContext.SpeakerName),
                    !string.IsNullOrWhiteSpace(dialogueContext.AddresseeHint),
                    structuredPrompt.Length,
                    null,
                    structuredPrompt,
                    normalizedText,
                    capabilityDecisionTokens));

            var response = await this.GenerateAsync(structuredPrompt, generationConfig, cancellationToken).ConfigureAwait(false);
            var rawStructuredPayload = ReadVisibleText(response);
            var structuredValidation =
                StructuredDialogueTranslationResponseValidator.ParseAndValidate(
                    rawStructuredPayload);

            if (!structuredValidation.IsValid ||
                !structuredValidation.Response.HasValue)
            {
                TranslatorMetricsCollector.RecordStructuredAttempt(
                    (int)Echoglossian.TransEngines.Gemini,
                    false,
                    usedGlossary,
                    structuredValidation.FailureReason ??
                    "unknown-structured-dialogue-failure");
                PluginRuntimeLog.Debug(
                    this.pluginLog,
                    StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
                        "Gemini",
                        this.model,
                        StructuredDialogueProviderCapability.JsonSchema,
                        "validation",
                        structuredValidation.FailureReason ??
                        "unknown-structured-dialogue-failure",
                        endpointScope: this.capabilityScope.EndpointScope,
                        route: route,
                        capabilityDecisionTokens: capabilityDecisionTokens,
                        glossaryApplied: usedGlossary,
                        responseExcerpt: rawStructuredPayload,
                        willRetryAsText: dialogueContext.Mode == StructuredDialogueMode.Auto));
                return null;
            }

            var translatedText =
                structuredValidation.Response.Value.TextTranslated.Trim();
            if (TranslationResultGuard.IsPersistableTranslation(translatedText))
            {
                TranslatorMetricsCollector.RecordStructuredAttempt(
                    (int)Echoglossian.TransEngines.Gemini,
                    true,
                    usedGlossary);

                PluginRuntimeLog.Debug(
                    this.pluginLog,
                    StructuredDialogueDiagnosticsHelper.FormatStructuredSuccessMessage(
                        this.capabilityScope,
                        route,
                        StructuredDialogueProviderCapability.JsonSchema,
                        usedGlossary,
                        rawStructuredPayload?.Length ?? 0,
                        translatedText.Length,
                        rawStructuredPayload ?? string.Empty,
                        translatedText));
                return structuredValidation.Response.Value with { TextTranslated = translatedText };
            }

            TranslatorMetricsCollector.RecordStructuredAttempt(
                (int)Echoglossian.TransEngines.Gemini,
                false,
                usedGlossary,
                "non-persistable-structured-result");
            PluginRuntimeLog.Debug(
                this.pluginLog,
                StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
                    "Gemini",
                    this.model,
                    StructuredDialogueProviderCapability.JsonSchema,
                    "validation",
                    "non-persistable-structured-result",
                    endpointScope: this.capabilityScope.EndpointScope,
                    route: route,
                    capabilityDecisionTokens: capabilityDecisionTokens,
                    glossaryApplied: usedGlossary,
                    responseExcerpt: rawStructuredPayload,
                    willRetryAsText: dialogueContext.Mode == StructuredDialogueMode.Auto));
            return null;
        }
        catch (ApiException ex) when (ex.StatusCode is 400 or 422 &&
            (ex.Message.Contains("schema", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("mime", StringComparison.OrdinalIgnoreCase)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var failure = LlmProviderFailure.Describe(ex);
            TranslatorMetricsCollector.RecordStructuredAttempt(
                (int)Echoglossian.TransEngines.Gemini,
                false,
                usedGlossary,
                failure);
            PluginRuntimeLog.Debug(
                this.pluginLog,
                StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
                    "Gemini",
                    this.model,
                    StructuredDialogueProviderCapability.JsonSchema,
                    "exception",
                    failure,
                    ex.StatusCode,
                    null,
                    this.capabilityScope.EndpointScope,
                    route,
                    capabilityDecisionTokens,
                    usedGlossary,
                    willRetryAsText: dialogueContext.Mode == StructuredDialogueMode.Auto));
            return null;
        }
    }

    /// <summary>Builds the configured text prompt with the selected dialogue context.</summary>
    private string BuildPrompt(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext? dialogueContext = null)
    {
        var prompt = PromptTemplateManager.RenderPrompt(
            this.promptTemplate,
            FixText(text),
            sourceLanguage,
            targetLanguage);

        if (!dialogueContext.HasValue)
        {
            return prompt;
        }

        return DialogueContextPromptHelper.AppendDialogueContext(
            prompt,
            dialogueContext.Value,
            FixText);
    }

    /// <summary>Reads the first candidate's answer while excluding separate thought parts.</summary>
    private static string ReadVisibleText(GenerateContentResponse response)
    {
        return string.Concat(response.Parts?.Where(part => part.Thought != true).Select(part => part.Text) ?? []);
    }

    /// <summary>Applies the current parameter policy to the options captured for this Gemini model.</summary>
    private GenerateContentConfig CreateGenerationConfig(out LlmCapabilityParameterDecision decision)
    {
        var sendTemperature = LlmCapabilityPolicyService.TryResolveTemperature(
            this.capabilityScope, this.temperature, out var temperature, out decision);
        var options = new GenerateContentConfig { Temperature = sendTemperature ? temperature : null };
        if (this.reasoningEffort is not null &&
            LlmCapabilityStaticCatalog.GetReasoningEffortLevels(this.capabilityScope).Contains(this.reasoningEffort))
        {
            options = options with
            {
                ThinkingConfig = new ThinkingConfig { ThinkingLevel = this.reasoningEffort.ToUpperInvariant() },
            };
        }

        return options;
    }

    /// <summary>Generates one response and records provider feedback only for parameters sent.</summary>
    private async Task<GenerateContentResponse> GenerateAsync(
        string prompt, GenerateContentConfig config, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var response = await this.client!.Models.GenerateContentAsync(
                this.model, prompt, config, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return response;
        }
        catch (ApiException ex) when (ex.StatusCode == 400)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (config.ThinkingConfig?.ThinkingLevel != null)
            {
                await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
                    this.capabilityScope, LlmCapabilityParameterName.ReasoningEffort, ex.StatusCode, ex.Message).ConfigureAwait(false);
            }

            if (config.Temperature.HasValue)
            {
                var learning = await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
                    this.capabilityScope, LlmCapabilityParameterName.Temperature, ex.StatusCode, ex.Message).ConfigureAwait(false);
                PluginRuntimeLog.Debug(this.pluginLog, $"Capability learning: promoted={learning.RulePromoted}, kind={learning.FailureKind}");
            }

            throw;
        }
    }
}

// <copyright file="ClaudeTranslator.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using Echoglossian.PluginUI.Helpers;
using SdkJson = System.Text.Json.JsonSerializer;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Helpers;

namespace Echoglossian.Translators;

/// <summary>
///     Translator implementation for Anthropic Claude using the Messages API.
/// </summary>
public class ClaudeTranslator : ITranslator, IDialogueContextAwareTranslator
{
    private readonly LlmCapabilityScope capabilityScope;
    private const string DefaultBaseUrl = "https://api.anthropic.com";
    private const string DefaultModel = "claude-sonnet-4-20250514";
    private const int MaxOutputTokens = 1024;

    private readonly AnthropicClient? client;
    private readonly string model;
    private readonly IPluginLog pluginLog;
    private readonly string promptTemplate;
    private readonly string? reasoningEffort;
    private readonly float temperature;
    private readonly ConcurrentTranslationRequestCache<StructuredDialogueTranslationResponse?> translationCache = new();

    /// <summary>
    ///     Initializes a new instance of the <see cref="ClaudeTranslator" /> class.
    /// </summary>
    /// <param name="pluginLog">The plugin log instance for diagnostics.</param>
    /// <param name="config">The active plugin configuration.</param>
    public ClaudeTranslator(IPluginLog pluginLog, Config config)
        : this(pluginLog, config, null)
    {
    }

    /// <summary>Creates the SDK client with an optional caller-owned HTTP transport.</summary>
    internal ClaudeTranslator(IPluginLog pluginLog, Config config, HttpClient? transport)
    {
        this.pluginLog = pluginLog;
        var baseUrl = string.IsNullOrWhiteSpace(config.ClaudeBaseUrl)
            ? DefaultBaseUrl
            : config.ClaudeBaseUrl;
        this.model = string.IsNullOrWhiteSpace(config.ClaudeModel)
            ? DefaultModel
            : config.ClaudeModel;
        this.capabilityScope = LlmCapabilityPolicyService.CreateScope(
            Echoglossian.TransEngines.Claude,
            "Anthropic",
            baseUrl,
            this.model);
        this.reasoningEffort = config.GetReasoningEffort(this.capabilityScope);
        this.temperature = config.ClaudeTemperature;
        this.promptTemplate = string.IsNullOrWhiteSpace(config.ClaudePrompt)
            ? PromptTemplateManager.DefaultPrompt
            : config.ClaudePrompt;

        if (string.IsNullOrWhiteSpace(config.ClaudeApiKey))
        {
            PluginRuntimeLog.Warning(
                this.pluginLog,
                Resources.APIKeyIsEmptyOrInvalidClaudeTranslationWillNotBeAvailable);
            return;
        }

        try
        {
            this.client = new AnthropicClient
            {
                ApiKey = config.ClaudeApiKey,
                BaseUrl = new Uri(baseUrl.TrimEnd('/') + "/").AbsoluteUri,
                HttpClient = transport ?? new HttpClient(),
                Timeout = TimeSpan.FromSeconds(100),
                MaxRetries = 0,
            };
        }
        catch (Exception ex)
        {
            PluginRuntimeLog.Error(this.pluginLog, $"Failed to initialize Claude HTTP client ({LlmProviderFailure.Describe(ex)}).");
        }
    }

    /// <inheritdoc/>
    public string Translate(string text, string sourceLanguage, string targetLanguage)
    {
        return this.TranslateAsync(text, sourceLanguage, targetLanguage)
            .GetAwaiter().GetResult() ?? string.Empty;
    }

    /// <inheritdoc/>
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
            return new StructuredDialogueTranslationResponse(string.Empty, Resources.ClaudeTranslationUnavailablePleaseCheckYourAPIKey);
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
    ///     Performs the actual Claude Messages API request for one cache key.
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
        if (dialogueContext is { Mode: not StructuredDialogueMode.PlainText } context)
        {
            var structuredTranslation =
                await this.TryTranslateStructuredDialogueAsync(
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

        string fullPrompt = this.BuildPrompt(
            text,
            sourceLanguage,
            targetLanguage,
            dialogueContext);

        try
        {
            var request = this.BuildRequest(fullPrompt, structured: false);
            var message = await this.SendMessageAsync(request, cancellationToken).ConfigureAwait(false);
            string translatedText = string.Concat(message.Content
                .Select(block => block.TryPickText(out var textBlock) ? textBlock.Text : null)
                .Where(blockText => !string.IsNullOrWhiteSpace(blockText)));

            translatedText = translatedText.Trim();
            if (!string.IsNullOrWhiteSpace(translatedText))
            {
                return PlainDialogueResponseHelper.Parse(translatedText, dialogueContext, fixText: true);
            }
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return LlmProviderFailure.Report(this.pluginLog, "Claude", ex);
        }

        return new StructuredDialogueTranslationResponse(string.Empty, string.Empty);
    }

    /// <summary>
    ///     Requests and validates a structured Anthropic dialogue translation.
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
                Echoglossian.TransEngines.Claude) != StructuredDialogueProviderCapability.JsonSchema)
        {
            return null;
        }

        IReadOnlyList<StructuredDialogueGlossaryEntry> glossaryEntries =
            dialogueContext.Glossary ?? StructuredDialogueGlossaryStore.GetEntries(
                sourceLanguage,
                targetLanguage);
        bool usedGlossary = glossaryEntries.Count > 0;
        IReadOnlyList<string> capabilityDecisionTokens = [];
        try
        {
            string normalizedText = FixText(text);
            StructuredDialogueTranslationRequest structuredRequest =
                StructuredDialogueTranslationRequestBuilder.Build(
                    normalizedText,
                    sourceLanguage,
                    targetLanguage,
                    TranslationSurfaceGroup.Dialogue,
                    dialogueContext,
                    glossaryEntries);
            string basePrompt = StructuredDialogueOpenAiToolHelper.RenderBasePrompt(this.promptTemplate, structuredRequest);
            string structuredPrompt =
                StructuredDialogueOpenAiToolHelper.BuildUserPrompt(
                    basePrompt,
                    structuredRequest);

            var request = this.BuildRequest(structuredPrompt, structured: true);
            var temperatureWasSent = request.RawBodyData.ContainsKey("temperature");
            var temperatureDecision = LlmCapabilityPolicyService.GetSnapshot(
                    this.capabilityScope)
                .GetDecision(LlmCapabilityParameterName.Temperature);
            capabilityDecisionTokens =
            [
                StructuredDialogueCapabilityDecisionLogFormatter.Format(
                    LlmCapabilityParameterName.Temperature,
                    temperatureDecision,
                    temperatureWasSent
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
                    "v1/messages",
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

            var message = await this.SendMessageAsync(request, cancellationToken).ConfigureAwait(false);
            string? rawStructuredPayload = null;
            foreach (var block in message.Content)
            {
                if (block.TryPickToolUse(out var tool) && tool.Name == StructuredDialogueAnthropicToolHelper.ToolName)
                {
                    rawStructuredPayload = SdkJson.Serialize(tool.Input);
                    break;
                }
            }

            StructuredDialogueResponseValidationResult structuredValidation =
                StructuredDialogueTranslationResponseValidator.ParseAndValidate(
                    rawStructuredPayload);

            if (!structuredValidation.IsValid ||
                !structuredValidation.Response.HasValue)
            {
                TranslatorMetricsCollector.RecordStructuredAttempt(
                    (int)Echoglossian.TransEngines.Claude,
                    false,
                    usedGlossary,
                    structuredValidation.FailureReason ??
                    "unknown-structured-dialogue-failure");
                PluginRuntimeLog.Debug(
                    this.pluginLog,
                    StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
                        this.capabilityScope.ProviderScope,
                        this.model,
                        StructuredDialogueProviderCapability.JsonSchema,
                        "validation",
                        structuredValidation.FailureReason ??
                        "unknown-structured-dialogue-failure",
                        endpointScope: this.capabilityScope.EndpointScope,
                        route: "v1/messages",
                        capabilityDecisionTokens: capabilityDecisionTokens,
                        glossaryApplied: usedGlossary,
                        responseExcerpt: rawStructuredPayload,
                        willRetryAsText: dialogueContext.Mode == StructuredDialogueMode.Auto));
                return null;
            }

            string translatedText =
                structuredValidation.Response.Value.TextTranslated.Trim();
            if (TranslationResultGuard.IsPersistableTranslation(translatedText))
            {
                TranslatorMetricsCollector.RecordStructuredAttempt(
                    (int)Echoglossian.TransEngines.Claude,
                    true,
                    usedGlossary);

                PluginRuntimeLog.Debug(
                    this.pluginLog,
                    StructuredDialogueDiagnosticsHelper.FormatStructuredSuccessMessage(
                        this.capabilityScope,
                        "v1/messages",
                        StructuredDialogueProviderCapability.JsonSchema,
                        usedGlossary,
                        rawStructuredPayload?.Length ?? 0,
                        translatedText.Length,
                        rawStructuredPayload ?? string.Empty,
                        translatedText));
                return structuredValidation.Response.Value with { TextTranslated = translatedText };
            }

            TranslatorMetricsCollector.RecordStructuredAttempt(
                (int)Echoglossian.TransEngines.Claude,
                false,
                usedGlossary,
                "non-persistable-structured-result");
            PluginRuntimeLog.Debug(
                this.pluginLog,
                StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
                    this.capabilityScope.ProviderScope,
                    this.model,
                    StructuredDialogueProviderCapability.JsonSchema,
                    "validation",
                    "non-persistable-structured-result",
                    endpointScope: this.capabilityScope.EndpointScope,
                    route: "v1/messages",
                    capabilityDecisionTokens: capabilityDecisionTokens,
                    glossaryApplied: usedGlossary,
                    responseExcerpt: rawStructuredPayload,
                    willRetryAsText: dialogueContext.Mode == StructuredDialogueMode.Auto));
            return null;
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var apiError = ex as AnthropicApiException;
            var statusCode = (int?)apiError?.StatusCode;
            var canUsePlainText = statusCode is 400 or 422 &&
                apiError?.ResponseBody?.Contains("tool", StringComparison.OrdinalIgnoreCase) == true;
            var failure = LlmProviderFailure.Describe(ex);
            TranslatorMetricsCollector.RecordStructuredAttempt(
                (int)Echoglossian.TransEngines.Claude,
                false,
                usedGlossary,
                failure);
            PluginRuntimeLog.Debug(
                this.pluginLog,
                StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
                    this.capabilityScope.ProviderScope,
                    this.model,
                    StructuredDialogueProviderCapability.JsonSchema,
                    "exception",
                    failure,
                    statusCode,
                    null,
                    this.capabilityScope.EndpointScope,
                    "v1/messages",
                    capabilityDecisionTokens,
                    usedGlossary,
                    willRetryAsText: canUsePlainText && dialogueContext.Mode == StructuredDialogueMode.Auto));
            return canUsePlainText ? null : new StructuredDialogueTranslationResponse(string.Empty, $"[{Resources.TranslationError} {failure}]");
        }
    }

    private string BuildPrompt(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext? dialogueContext = null)
    {
        string prompt = this.promptTemplate
            .Replace("{text}", text, StringComparison.Ordinal)
            .Replace("{sourceLanguage}", sourceLanguage, StringComparison.Ordinal)
            .Replace("{targetLanguage}", targetLanguage, StringComparison.Ordinal);

        if (!dialogueContext.HasValue)
        {
            return prompt;
        }

        return DialogueContextPromptHelper.AppendDialogueContext(
            prompt,
            dialogueContext.Value,
            FixText);
    }

    /// <summary>Builds one Messages request with the configured model and eligible options.</summary>
    private MessageCreateParams BuildRequest(string prompt, bool structured)
    {
        var request = new MessageCreateParams
        {
            Model = this.model,
            MaxTokens = MaxOutputTokens,
            Messages = [new UserMessageParam(prompt)],
        };

        // Effort also controls output without enabling extended thinking on forced tool calls.
        if (this.reasoningEffort is not null &&
            LlmCapabilityStaticCatalog.GetReasoningEffortLevels(this.capabilityScope).Contains(this.reasoningEffort))
        {
            request = request with { OutputConfig = new OutputConfig { Effort = this.reasoningEffort } };
        }

        if (structured)
        {
            var schema = SdkJson.Deserialize<InputSchema>(StructuredDialogueAnthropicToolHelper.BuildInputSchemaJson())!;
            request = request with
            {
                Tools = [new Tool
                {
                    Name = StructuredDialogueAnthropicToolHelper.ToolName,
                    Description = StructuredDialogueAnthropicToolHelper.ToolDescription,
                    InputSchema = schema,
                }],
                ToolChoice = new ToolChoiceTool { Name = StructuredDialogueAnthropicToolHelper.ToolName },
            };
        }

        // The SDK omits a typed temperature property. Older models can accept it on this endpoint.
        if (LlmCapabilityPolicyService.TryResolveTemperature(this.capabilityScope, this.temperature, out var temperature, out _))
        {
            var body = request.RawBodyData.ToDictionary();
            body["temperature"] = SdkJson.SerializeToElement(temperature);
            request = MessageCreateParams.FromRawUnchecked(request.RawHeaderData, request.RawQueryData, body);
        }

        return request;
    }

    /// <summary>Dispatches once and records feedback only for parameters sent to this model and endpoint.</summary>
    private async Task<Message> SendMessageAsync(MessageCreateParams request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var message = await this.client!.Messages.Create(request, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return message;
        }
        catch (AnthropicApiException ex) when ((int?)ex.StatusCode == 400)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.OutputConfig?.Effort is not null)
            {
                await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
                    this.capabilityScope, LlmCapabilityParameterName.ReasoningEffort, 400, ex.ResponseBody).ConfigureAwait(false);
            }

            if (request.RawBodyData.ContainsKey("temperature"))
            {
                await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
                    this.capabilityScope, LlmCapabilityParameterName.Temperature, 400, ex.ResponseBody).ConfigureAwait(false);
            }

            throw;
        }
    }
}

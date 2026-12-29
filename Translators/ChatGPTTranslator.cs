// <copyright file="ChatGPTTranslator.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text;
using Echoglossian.PluginUI.Helpers;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Helpers;
using Echoglossian.Translators.OpenAI;
using OpenAI;
using OpenAI.Chat;

namespace Echoglossian.Translators;

public class ChatGPTTranslator : ITranslator, IDialogueContextAwareTranslator
{
    private readonly LlmCapabilityScope capabilityScope;
    private readonly ChatClient? chatClient;
    private readonly string model;
    private readonly string? reasoningEffort;
    private readonly IPluginLog pluginLog;
    private readonly string promptTemplate;
    private readonly float temperature;
    private readonly ConcurrentTranslationRequestCache<StructuredDialogueTranslationResponse?> translationCache = new();
    private readonly string unavailableMessage;

    /// <summary>
    ///     Initializes a new instance of the <see cref="ChatGPTTranslator" /> class.
    /// </summary>
    /// <param name="pluginLog"></param>
    /// <param name="config">The active plugin configuration.</param>
    public ChatGPTTranslator(IPluginLog pluginLog, Config config)
        : this(pluginLog, config, null)
    {
    }

    /// <summary>Creates a translator with an optional SDK transport.</summary>
    internal ChatGPTTranslator(IPluginLog pluginLog, Config config, PipelineTransport? transport)
    {
        this.pluginLog = pluginLog;
        this.temperature = config.ChatGptTemperature;
        this.promptTemplate = string.IsNullOrWhiteSpace(config.ChatGptPrompt)
            ? PromptTemplateManager.GetDefaultPrompt(Echoglossian.PromptType.ChatGPT)
            : config.ChatGptPrompt;

        var providerSettings =
            OpenAiProviderVariantHelper.ResolveActiveSettings(config);
        var baseUrl = providerSettings.BaseUrl;
        var apiKey = providerSettings.ApiKey;
        this.model = providerSettings.Model;
        this.capabilityScope = LlmCapabilityPolicyService.CreateScope(
            Echoglossian.TransEngines.ChatGPT,
            providerSettings.ProviderName,
            baseUrl,
            this.model);
        this.reasoningEffort = config.GetReasoningEffort(this.capabilityScope);
        this.unavailableMessage =
            OpenAiProviderVariantHelper.ResolveUnavailableMessage(
                providerSettings.Variant);

        if (string.IsNullOrWhiteSpace(apiKey) ||
            string.IsNullOrWhiteSpace(baseUrl) ||
            string.IsNullOrWhiteSpace(this.model))
        {
            PluginRuntimeLog.Warning(
                this.pluginLog,
                OpenAiProviderVariantHelper.ResolveConfigurationWarning(
                    providerSettings.Variant));
            this.chatClient = null;
        }
        else
        {
            try
            {
                PluginRuntimeLog.Debug(
                    this.pluginLog,
                    $"ChatGPTTranslator: provider={providerSettings.ProviderName}, temperature={this.temperature}");

                var clientOptions = new OpenAIClientOptions
                {
                    Endpoint = new Uri(LlmCapabilityScope.RequireApiRoot(baseUrl)),
                    RetryPolicy = new ClientRetryPolicy(0),
                };
                if (transport is not null)
                {
                    clientOptions.Transport = transport;
                }

                this.chatClient = new ChatClient(
                    this.model,
                    new ApiKeyCredential(apiKey),
                    clientOptions);
            }
            catch (Exception ex)
            {
                PluginRuntimeLog.Error(
                    this.pluginLog,
                    $"Failed to initialize GPT ChatClient ({LlmProviderFailure.Describe(ex)}).");
                this.chatClient = null;
            }
        }
    }

    /// <summary>
    ///     Translates the specified text from the source language to the target
    ///     language.
    /// </summary>
    /// <param name="text">The text to translate.</param>
    /// <param name="sourceLanguage">The source language of the text.</param>
    /// <param name="targetLanguage">The target language for the translation.</param>
    /// <returns>The translated text.</returns>
    public string Translate(
        string text,
        string sourceLanguage,
        string targetLanguage)
    {
        return this.TranslateAsync(text, sourceLanguage, targetLanguage)
            .GetAwaiter().GetResult() ?? string.Empty;
    }

    /// <summary>
    ///     Translates the specified text from the source language to the target
    ///     language asynchronously.
    /// </summary>
    /// <param name="text">The text to translate.</param>
    /// <param name="sourceLanguage">The source language of the text.</param>
    /// <param name="targetLanguage">The target language for the translation.</param>
    /// <returns>
    ///     A task that represents the asynchronous translation operation. The
    ///     task result contains the translated text.
    /// </returns>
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
        if (this.chatClient == null)
        {
            return new StructuredDialogueTranslationResponse(string.Empty, this.unavailableMessage);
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
    ///     Performs the actual OpenAI chat completion call for a single cache
    ///     key. Concurrent callers for the same key share the same in-flight
    ///     task.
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

        var prompt = this.BuildPrompt(
            text,
            sourceLanguage,
            targetLanguage,
            dialogueContext);

        var temperatureWasSent = false;
        var reasoningEffortWasSent = false;
        try
        {
            var chatCompletionOptions = new ChatCompletionOptions();
            temperatureWasSent = this.ApplyTemperaturePolicy(chatCompletionOptions);
            reasoningEffortWasSent = this.ApplyConfiguredReasoningEffort(chatCompletionOptions);

            var messages = new List<ChatMessage>
            {
                ChatMessage.CreateUserMessage(prompt),
            };

            cancellationToken.ThrowIfCancellationRequested();
            ChatCompletion completion =
                await this.chatClient!.CompleteChatAsync(
                    messages,
                    chatCompletionOptions,
                    cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var translatedText = completion.Content.Count > 0
                ? completion.Content[0].Text?.Trim() ?? string.Empty
                : string.Empty;

            if (!string.IsNullOrEmpty(translatedText))
            {
                return PlainDialogueResponseHelper.Parse(translatedText, dialogueContext);
            }
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reasoningEffortWasSent)
            {
                await this.LearnReasoningEffortFailureAsync(ex).ConfigureAwait(false);
            }

            if (temperatureWasSent)
            {
                await this.LearnTemperatureFailureAsync(ex).ConfigureAwait(false);
            }

            return LlmProviderFailure.Report(this.pluginLog, "ChatGPT", ex);
        }

        return new StructuredDialogueTranslationResponse(string.Empty, string.Empty);
    }

    /// <summary>
    ///     Attempts the first live structured dialogue path for OpenAI-family
    ///     providers using a strict response schema or a forced tool call.
    ///     Auto mode can retry in plain text after an incompatible format.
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
                Echoglossian.TransEngines.ChatGPT) != StructuredDialogueProviderCapability.JsonSchema)
        {
            return null;
        }

        var glossaryEntries = dialogueContext.Glossary ?? StructuredDialogueGlossaryStore.GetEntries(
            sourceLanguage,
            targetLanguage);
        var usedGlossary = glossaryEntries.Count > 0;
        var temperatureWasSent = false;
        var reasoningEffortWasSent = false;
        IReadOnlyList<string> capabilityDecisionTokens = [];
        try
        {
            var normalizedText = FixText(text);
            var structuredRequest = StructuredDialogueTranslationRequestBuilder.Build(
                normalizedText,
                sourceLanguage,
                targetLanguage,
                TranslationSurfaceGroup.Dialogue,
                dialogueContext,
                glossaryEntries);
            var basePrompt = StructuredDialogueOpenAiToolHelper.RenderBasePrompt(this.promptTemplate, structuredRequest);
            var schema = BinaryData.FromString(StructuredDialogueOpenAiToolHelper.BuildFunctionParametersSchemaJson());
            var schemaName = StructuredDialogueOpenAiToolHelper.ToolFunctionName;
            var chatCompletionOptions = new ChatCompletionOptions();
            string structuredPrompt;
            // This model rejects forced functions with its default reasoning effort on Chat Completions.
            if (LlmCapabilityStaticCatalog.UsesOpenAiResponseSchema(this.capabilityScope))
            {
                reasoningEffortWasSent = this.ApplyConfiguredReasoningEffort(chatCompletionOptions);
                chatCompletionOptions.ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat(
                    schemaName, schema, jsonSchemaIsStrict: true);
                structuredPrompt = $"{basePrompt}\n\nReturn only JSON matching the response schema.\n\n" +
                    "Structured dialogue request JSON:\n" +
                    StructuredDialogueOpenAiToolHelper.SerializeRequestPayload(structuredRequest);
            }
            else
            {
                chatCompletionOptions.Tools.Add(ChatTool.CreateFunctionTool(
                    schemaName, StructuredDialogueOpenAiToolHelper.ToolFunctionDescription, schema, true));
                chatCompletionOptions.ToolChoice = ChatToolChoice.CreateFunctionChoice(schemaName);
                reasoningEffortWasSent = this.ApplyStructuredReasoningEffortPolicy(chatCompletionOptions);
                structuredPrompt = StructuredDialogueOpenAiToolHelper.BuildUserPrompt(basePrompt, structuredRequest);
            }

            temperatureWasSent = this.ApplyTemperaturePolicy(chatCompletionOptions);

            var capabilitySnapshot = LlmCapabilityPolicyService.GetSnapshot(
                this.capabilityScope);
            var temperatureDecision = capabilitySnapshot.GetDecision(
                LlmCapabilityParameterName.Temperature);
            var reasoningDecision = capabilitySnapshot.GetDecision(
                LlmCapabilityParameterName.ReasoningEffort);
#pragma warning disable OPENAI001
            var reasoningEffortExplicitlyDisabled = reasoningEffortWasSent &&
                chatCompletionOptions.ReasoningEffortLevel == ChatReasoningEffortLevel.None;
#pragma warning restore OPENAI001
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
                StructuredDialogueCapabilityDecisionLogFormatter.Format(
                    LlmCapabilityParameterName.ReasoningEffort,
                    reasoningDecision,
                    reasoningEffortExplicitlyDisabled
                        ? StructuredDialogueCapabilityEmissionMode.ExplicitDisable
                        : reasoningEffortWasSent
                            ? StructuredDialogueCapabilityEmissionMode.SentConfigured
                            : reasoningDecision.OmitWhenDefaultOnly
                                ? StructuredDialogueCapabilityEmissionMode.OmittedDefaultOnly
                                : reasoningDecision.SupportState == LlmCapabilitySupportState.Supported
                                    ? StructuredDialogueCapabilityEmissionMode.OmittedSupported
                                    : reasoningDecision.SupportState == LlmCapabilitySupportState.Unsupported
                                        ? StructuredDialogueCapabilityEmissionMode.OmittedUnsupported
                                        : StructuredDialogueCapabilityEmissionMode.OmittedUnknown),
            ];

            var messages = new List<ChatMessage>
            {
                ChatMessage.CreateUserMessage(structuredPrompt),
            };

            PluginRuntimeLog.Debug(
                this.pluginLog,
                StructuredDialogueDiagnosticsHelper.FormatStructuredStartMessage(
                    this.capabilityScope,
                    "chat/completions",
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

            cancellationToken.ThrowIfCancellationRequested();
            ChatCompletion completion =
                await this.chatClient!.CompleteChatAsync(
                    messages,
                    chatCompletionOptions,
                    cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var rawStructuredPayload = this.ExtractStructuredPayload(
                completion);
            var structuredValidation =
                StructuredDialogueTranslationResponseValidator.ParseAndValidate(
                    rawStructuredPayload);

            if (!structuredValidation.IsValid ||
                !structuredValidation.Response.HasValue)
            {
                TranslatorMetricsCollector.RecordStructuredAttempt(
                    (int)Echoglossian.TransEngines.ChatGPT,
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
                        route: "chat/completions",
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
                    (int)Echoglossian.TransEngines.ChatGPT,
                    true,
                    usedGlossary);

                PluginRuntimeLog.Debug(
                    this.pluginLog,
                    StructuredDialogueDiagnosticsHelper.FormatStructuredSuccessMessage(
                        this.capabilityScope,
                        "chat/completions",
                        StructuredDialogueProviderCapability.JsonSchema,
                        usedGlossary,
                        rawStructuredPayload.Length,
                        translatedText.Length,
                        rawStructuredPayload,
                        translatedText));
                return structuredValidation.Response.Value with { TextTranslated = translatedText };
            }

            TranslatorMetricsCollector.RecordStructuredAttempt(
                (int)Echoglossian.TransEngines.ChatGPT,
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
                    route: "chat/completions",
                    capabilityDecisionTokens: capabilityDecisionTokens,
                    glossaryApplied: usedGlossary,
                    responseExcerpt: rawStructuredPayload,
                    willRetryAsText: dialogueContext.Mode == StructuredDialogueMode.Auto));
            return null;
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reasoningEffortWasSent)
            {
                await this.LearnReasoningEffortFailureAsync(ex).ConfigureAwait(false);
            }

            if (temperatureWasSent)
            {
                await this.LearnTemperatureFailureAsync(ex).ConfigureAwait(false);
            }

            var failure = LlmProviderFailure.Describe(ex);
            TranslatorMetricsCollector.RecordStructuredAttempt(
                (int)Echoglossian.TransEngines.ChatGPT,
                false,
                usedGlossary,
                failure);
            if (ex is not ClientResultException providerError ||
                !OpenAiCompatibleTranslationClient.IsUnsupportedFormat(providerError))
            {
                PluginRuntimeLog.Error(this.pluginLog, $"OpenAI structured translation failed ({failure}).");
                return new StructuredDialogueTranslationResponse(string.Empty, $"[{Resources.TranslationError} {failure}]");
            }

            PluginRuntimeLog.Debug(
                this.pluginLog,
                StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
                    this.capabilityScope.ProviderScope,
                    this.model,
                    StructuredDialogueProviderCapability.JsonSchema,
                    "exception",
                    failure,
                    providerError.Status,
                    null,
                    this.capabilityScope.EndpointScope,
                    "chat/completions",
                    capabilityDecisionTokens,
                    usedGlossary,
                    willRetryAsText: dialogueContext.Mode == StructuredDialogueMode.Auto));
            return null;
        }
    }

    /// <summary>
    ///     Extracts one raw structured payload from the OpenAI-family response,
    ///     preferring forced tool-call arguments and then falling back to any
    ///     direct text content when a compatible endpoint ignores tool calling.
    /// </summary>
    /// <param name="completion">The provider completion.</param>
    /// <returns>The raw structured payload string, if any.</returns>
    private string ExtractStructuredPayload(ChatCompletion completion)
    {
        foreach (var toolCall in completion.ToolCalls)
        {
            if (toolCall.Kind == ChatToolCallKind.Function &&
                string.Equals(
                    toolCall.FunctionName,
                    StructuredDialogueOpenAiToolHelper.ToolFunctionName,
                    StringComparison.Ordinal))
            {
                return toolCall.FunctionArguments?.ToString() ?? string.Empty;
            }
        }

        if (completion.Content.Count == 0)
        {
            return string.Empty;
        }

        StringBuilder builder = new();
        foreach (var contentPart in completion.Content)
        {
            builder.Append(contentPart.Text);
        }

        return builder.ToString().Trim();
    }

    /// <summary>
    ///     Applies the shared temperature decision to an OpenAI SDK request.
    /// </summary>
    /// <param name="options">The completion options to sanitize.</param>
    /// <returns>
    ///     <see langword="true" /> when temperature was added; otherwise,
    ///     <see langword="false" />.
    /// </returns>
    internal bool ApplyTemperaturePolicy(ChatCompletionOptions options)
    {
        if (!LlmCapabilityPolicyService.TryResolveTemperature(
                this.capabilityScope,
                this.temperature,
                out var sanitizedTemperature,
                out _))
        {
            return false;
        }

        options.Temperature = sanitizedTemperature;
        return true;
    }

    /// <summary>Applies the explicit value only while this route and model support it.</summary>
    private bool ApplyConfiguredReasoningEffort(ChatCompletionOptions options)
    {
        if (this.reasoningEffort is null ||
            !LlmCapabilityStaticCatalog.GetReasoningEffortLevels(this.capabilityScope).Contains(this.reasoningEffort))
        {
            return false;
        }

#pragma warning disable OPENAI001
        options.ReasoningEffortLevel = new ChatReasoningEffortLevel(this.reasoningEffort);
#pragma warning restore OPENAI001
        return true;
    }

    /// <summary>
    ///     Applies the effective structured reasoning-effort capability policy
    ///     to an OpenAI SDK completion request.
    /// </summary>
    /// <param name="options">The completion options to sanitize.</param>
    /// <returns>
    ///     <see langword="true" /> when a configured reasoning-effort value
    ///     or an explicit provider disable remains eligible for transmission;
    ///     otherwise, <see langword="false" />.
    /// </returns>
    internal bool ApplyStructuredReasoningEffortPolicy(
        ChatCompletionOptions options)
    {
        var decision = LlmCapabilityPolicyService.GetSnapshot(
                this.capabilityScope)
            .GetDecision(LlmCapabilityParameterName.ReasoningEffort);

        if (decision.SupportState == LlmCapabilitySupportState.Supported &&
            !decision.OmitWhenDefaultOnly)
        {
#pragma warning disable OPENAI001
            return this.ApplyConfiguredReasoningEffort(options) || options.ReasoningEffortLevel is not null;
#pragma warning restore OPENAI001
        }

        // Discovery copies the official family rule into an exact-model overlay.
        // An observed rejection or a default-only rule still prohibits sending even "none".
        if (decision is { SupportState: LlmCapabilitySupportState.Unsupported, OmitWhenDefaultOnly: false, Source: "StaticDefault" or "LiveRefresh" } &&
            this.capabilityScope is { ProviderScope: "OpenAI", EndpointScope: "https://api.openai.com/v1" } &&
            this.capabilityScope.ModelId.StartsWith("gpt-5.6-", StringComparison.Ordinal))
        {
#pragma warning disable OPENAI001
            options.ReasoningEffortLevel = ChatReasoningEffortLevel.None;
#pragma warning restore OPENAI001
            return true;
        }

#pragma warning disable OPENAI001
        options.ReasoningEffortLevel = null;
#pragma warning restore OPENAI001
        return false;
    }

    /// <summary>
    ///     Records a sanitized exact-model temperature observation from an
    ///     OpenAI SDK request failure.
    /// </summary>
    /// <param name="exception">The provider exception associated with the request.</param>
    private async Task LearnTemperatureFailureAsync(Exception exception)
    {
        var statusCode = LlmProviderFailure.GetStatusCode(exception);
        var responseText = exception is ClientResultException responseException
            ? responseException.GetRawResponse()?.Content?.ToString()
            : null;
        var learning = await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
            this.capabilityScope,
            LlmCapabilityParameterName.Temperature,
            statusCode,
            responseText ?? exception.Message);
        PluginRuntimeLog.Debug(
            this.pluginLog,
            $"Capability learning: promoted={learning.RulePromoted}, kind={learning.FailureKind}");
    }

    /// <summary>
    ///     Records exact-model reasoning-effort feedback from a structured
    ///     OpenAI SDK request failure.
    /// </summary>
    /// <param name="exception">The provider exception associated with the request.</param>
    private async Task LearnReasoningEffortFailureAsync(Exception exception)
    {
        var statusCode = LlmProviderFailure.GetStatusCode(exception);
        var responseText = exception is ClientResultException responseException
            ? responseException.GetRawResponse()?.Content?.ToString()
            : null;
        var learning = await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
            this.capabilityScope,
            LlmCapabilityParameterName.ReasoningEffort,
            statusCode,
            responseText ?? exception.Message);
        PluginRuntimeLog.Debug(
            this.pluginLog,
            $"Capability learning: promoted={learning.RulePromoted}, kind={learning.FailureKind}");
    }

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
}

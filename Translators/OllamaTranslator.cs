// <copyright file="OllamaTranslator.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.ClientModel;
using Echoglossian.PluginUI.Helpers;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Helpers;
using Echoglossian.Translators.OpenAI;
using OpenAI.Chat;

namespace Echoglossian.Translators;

public class OllamaTranslator : ITranslator, IDialogueContextAwareTranslator
{
    private const string ChatRoute = "chat/completions";
    private const string NativeRoute = "/api/generate";
    private readonly ChatClient chatClient;
    private readonly string endpoint;
    private readonly HttpClient httpClient;
    private readonly string model;
    private readonly IPluginLog pluginLog;
    private readonly string promptTemplate;
    private readonly LlmCapabilityScope capabilityScope;
    private readonly float temperature;
    private readonly ConcurrentTranslationRequestCache<StructuredDialogueTranslationResponse?> translationCache = new();
    private volatile bool nativeOnly;
    private volatile bool nativeForSchema;

    /// <summary>Creates an Ollama translator for the configured server and model.</summary>
    public OllamaTranslator(IPluginLog pluginLog, Config config)
        : this(pluginLog, config, new HttpClient())
    {
    }

    /// <summary>Creates both Ollama transports over the same HTTP client.</summary>
    internal OllamaTranslator(IPluginLog pluginLog, Config config, HttpClient httpClient)
    {
        this.pluginLog = pluginLog;
        this.endpoint =
            config.OllamaUrl?.TrimEnd('/') ?? "http://localhost:11434";
        this.model = config.OllamaModel ?? "llama3";
        this.capabilityScope = LlmCapabilityPolicyService.CreateScope(
            Echoglossian.TransEngines.Ollama,
            "Ollama",
            this.endpoint,
            this.model);
        this.promptTemplate = string.IsNullOrWhiteSpace(config.OllamaPrompt)
            ? PromptTemplateManager.GetDefaultPrompt(Echoglossian.PromptType.Ollama)
            : config.OllamaPrompt;
        this.temperature = config.OllamaTemperature;

        this.httpClient = httpClient;
        this.httpClient.BaseAddress = new Uri(this.endpoint + "/v1/");
        this.httpClient.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/json"));
        this.chatClient = OpenAiCompatibleTranslationClient.CreateClient(this.httpClient, this.model, null);
    }

    public string Translate(
        string text,
        string sourceLanguage,
        string targetLanguage)
    {
        return this.TranslateAsync(text, sourceLanguage, targetLanguage)
            .GetAwaiter().GetResult() ?? string.Empty;
    }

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
        DialogueTranslationContext dialogueContext)
    {
        return this.TranslateCachedAsync(text, sourceLanguage, targetLanguage,
            DialogueContextPromptHelper.HasUsableDialogueContext(dialogueContext) ? dialogueContext : null);
    }

    /// <summary>Shares the complete result for equivalent requests, including the translated speaker when available.</summary>
    private async Task<StructuredDialogueTranslationResponse?> TranslateCachedAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext? dialogueContext)
    {
        var cacheKey = dialogueContext is { } context
            ? DialogueContextPromptHelper.BuildDialogueContextCacheKey(text, sourceLanguage, targetLanguage, context)
            : $"{text}_{sourceLanguage}_{targetLanguage}";
        if (this.translationCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        return await this.translationCache.GetOrAddAsync(cacheKey, async () =>
        {
            var response = await this.TranslateCoreAsync(text, sourceLanguage, targetLanguage, dialogueContext).ConfigureAwait(false);
            if (response is { } result && (dialogueContext?.CanCache(text, result.TextTranslated) ??
                TranslationResultGuard.IsPersistableTranslation(result.TextTranslated)))
            {
                this.translationCache.Remember(cacheKey, result);
            }

            return response;
        }).ConfigureAwait(false);
    }

    /// <summary>
    ///     Performs the actual Ollama translation request for one cache key.
    /// </summary>
    /// <param name="text">The text to translate.</param>
    /// <param name="sourceLanguage">The source language of the text.</param>
    /// <param name="targetLanguage">The target language for the translation.</param>
    /// <param name="dialogueContext">The optional captured dialogue context.</param>
    /// <returns>The translated fields or a text-only error placeholder.</returns>
    private async Task<StructuredDialogueTranslationResponse?> TranslateCoreAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext? dialogueContext = null)
    {
        if (dialogueContext is { Mode: not StructuredDialogueMode.PlainText } context)
        {
            var structuredTranslation =
                await this.TryTranslateStructuredDialogueAsync(
                    text,
                    sourceLanguage,
                    targetLanguage,
                    context).ConfigureAwait(false);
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

        try
        {
            var reply = await this.SendRequestAsync(
                prompt, false, this.GetTemperature(),
                allowTransportFallback: !dialogueContext.HasValue || dialogueContext.Value.Mode == StructuredDialogueMode.PlainText).ConfigureAwait(false);
            var output = reply.Text?.Trim();

            if (!string.IsNullOrWhiteSpace(output))
            {
                return PlainDialogueResponseHelper.Parse(output.Trim('"'), dialogueContext, fixText: true);
            }

            PluginRuntimeLog.Warning(this.pluginLog, "OllamaTranslator: No output returned.");
            return new StructuredDialogueTranslationResponse(string.Empty, $"[{Resources.TranslationError} No translation received from Ollama]");
        }
        catch (Exception ex)
        {
            return LlmProviderFailure.Report(this.pluginLog, "Ollama", ex);
        }
    }

    /// <summary>
    ///     Requests and validates a structured Ollama dialogue translation.
    /// </summary>
    /// <param name="text">The visible source text.</param>
    /// <param name="sourceLanguage">The source language.</param>
    /// <param name="targetLanguage">The target language.</param>
    /// <param name="dialogueContext">The runtime-only dialogue context.</param>
    /// <returns>
    ///     The translated fields or a terminal error. Only Auto may retry
    ///     in plain text when this method returns <see langword="null" />.
    /// </returns>
    private async Task<StructuredDialogueTranslationResponse?> TryTranslateStructuredDialogueAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext dialogueContext)
    {
        if (StructuredDialogueCapabilityHelper.GetPreferredCapability(
                Echoglossian.TransEngines.Ollama) != StructuredDialogueProviderCapability.JsonSchema)
        {
            return null;
        }

        var glossaryEntries = dialogueContext.Glossary ?? StructuredDialogueGlossaryStore.GetEntries(
            sourceLanguage,
            targetLanguage);
        var usedGlossary = glossaryEntries.Count > 0;
        IReadOnlyList<string> capabilityDecisionTokens = [];
        var route = ChatRoute;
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
            var temperature = this.GetTemperature();
            var temperatureDecision = LlmCapabilityPolicyService.GetSnapshot(
                    this.capabilityScope)
                .GetDecision(LlmCapabilityParameterName.Temperature);
            capabilityDecisionTokens =
            [
                StructuredDialogueCapabilityDecisionLogFormatter.Format(
                    LlmCapabilityParameterName.Temperature,
                    temperatureDecision,
                    temperature.HasValue
                        ? StructuredDialogueCapabilityEmissionMode.SentConfigured
                        : temperatureDecision.OmitWhenDefaultOnly
                            ? StructuredDialogueCapabilityEmissionMode.OmittedDefaultOnly
                            : temperatureDecision.SupportState == LlmCapabilitySupportState.Unsupported
                                ? StructuredDialogueCapabilityEmissionMode.OmittedUnsupported
                                : StructuredDialogueCapabilityEmissionMode.OmittedUnknown),
            ];
            var reply = await this.SendRequestAsync(structuredPrompt, true, temperature, (requestRoute, length) =>
            {
                route = requestRoute;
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
                        length,
                        structuredPrompt,
                        normalizedText,
                        capabilityDecisionTokens));
            }).ConfigureAwait(false);
            var rawStructuredPayload = reply.Text;
            var structuredValidation =
                StructuredDialogueTranslationResponseValidator.ParseAndValidate(
                    rawStructuredPayload);

            if (!structuredValidation.IsValid ||
                !structuredValidation.Response.HasValue)
            {
                TranslatorMetricsCollector.RecordStructuredAttempt(
                    (int)Echoglossian.TransEngines.Ollama,
                    false,
                    usedGlossary,
                    structuredValidation.FailureReason ??
                    "unknown-structured-dialogue-failure");
                PluginRuntimeLog.Debug(
                    this.pluginLog,
                    StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
                        "Ollama",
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
                        willRetryAsText: dialogueContext.Mode == StructuredDialogueMode.Auto && !reply.UsedFallback));
                return reply.UsedFallback ? new StructuredDialogueTranslationResponse(string.Empty, $"[{Resources.TranslationError} Invalid structured Ollama response]") : null;
            }

            var translatedText =
                structuredValidation.Response.Value.TextTranslated.Trim();
            if (TranslationResultGuard.IsPersistableTranslation(translatedText))
            {
                TranslatorMetricsCollector.RecordStructuredAttempt(
                    (int)Echoglossian.TransEngines.Ollama,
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
                (int)Echoglossian.TransEngines.Ollama,
                false,
                usedGlossary,
                "non-persistable-structured-result");
            PluginRuntimeLog.Debug(
                this.pluginLog,
                StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
                    "Ollama",
                    this.model,
                    StructuredDialogueProviderCapability.JsonSchema,
                    "validation",
                    "non-persistable-structured-result",
                    endpointScope: this.capabilityScope.EndpointScope,
                    route: route,
                    capabilityDecisionTokens: capabilityDecisionTokens,
                    glossaryApplied: usedGlossary,
                    responseExcerpt: rawStructuredPayload,
                    willRetryAsText: dialogueContext.Mode == StructuredDialogueMode.Auto && !reply.UsedFallback));
            return reply.UsedFallback ? new StructuredDialogueTranslationResponse(string.Empty, $"[{Resources.TranslationError} Invalid structured Ollama response]") : null;
        }
        catch (Exception ex)
        {
            var failure = LlmProviderFailure.Describe(ex);
            TranslatorMetricsCollector.RecordStructuredAttempt(
                (int)Echoglossian.TransEngines.Ollama,
                false,
                usedGlossary,
                failure);
            PluginRuntimeLog.Debug(
                this.pluginLog,
                StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
                    "Ollama",
                    this.model,
                    StructuredDialogueProviderCapability.JsonSchema,
                    "exception",
                    failure,
                    LlmProviderFailure.GetStatusCode(ex),
                    null,
                    this.capabilityScope.EndpointScope,
                    route,
                    capabilityDecisionTokens,
                    usedGlossary,
                    willRetryAsText: false));
            return new StructuredDialogueTranslationResponse(string.Empty, $"[{Resources.TranslationError} Ollama error: {failure}]");
        }
    }

    private string BuildPrompt(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext? dialogueContext = null)
    {
        var fixedText = FixText(text);
        var prompt = this.promptTemplate
            .Replace("{text}", fixedText)
            .Replace("{sourceLanguage}", sourceLanguage)
            .Replace("{targetLanguage}", targetLanguage);

        if (!dialogueContext.HasValue)
        {
            return prompt;
        }

        return DialogueContextPromptHelper.AppendDialogueContext(
            prompt,
            dialogueContext.Value,
            FixText);
    }

    /// <summary>Gets the temperature permitted by the model's active capability policy.</summary>
    private float? GetTemperature()
    {
        return LlmCapabilityPolicyService.TryResolveTemperature(
            this.capabilityScope, this.temperature, out var value, out _) ? value : null;
    }

    /// <summary>Sends the request through Chat Completions or the native Ollama generate endpoint.</summary>
    private async Task<(string? Text, bool UsedFallback)> SendRequestAsync(
        string prompt,
        bool structured,
        float? temperature,
        Action<string, int?>? onDispatch = null,
        bool allowTransportFallback = true)
    {
        var usedFallback = false;
        if (!this.nativeOnly && !(structured && this.nativeForSchema))
        {
            var options = new ChatCompletionOptions { Temperature = temperature };
            if (structured)
            {
                options.ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat(
                    StructuredDialogueOpenAiToolHelper.ToolFunctionName,
                    BinaryData.FromString(StructuredDialogueOpenAiToolHelper.BuildFunctionParametersSchemaJson()),
                    jsonSchemaIsStrict: true);
            }

            onDispatch?.Invoke(ChatRoute, null);
            try
            {
                ChatCompletion completion = await this.chatClient.CompleteChatAsync(
                    [ChatMessage.CreateUserMessage(prompt)], options).ConfigureAwait(false);
                return (completion.Content.FirstOrDefault()?.Text, false);
            }
            catch (ClientResultException exception)
            {
                var body = exception.GetRawResponse()?.Content?.ToString() ?? string.Empty;
                if (temperature.HasValue)
                {
                    await this.LearnTemperatureFailureAsync(exception.Status, body).ConfigureAwait(false);
                }

                if (!allowTransportFallback)
                {
                    throw;
                }

                if (exception.Status is 405 or 501 ||
                    (exception.Status == 404 && body.Trim().Equals("404 page not found", StringComparison.OrdinalIgnoreCase)))
                {
                    this.nativeOnly = true;
                }
                else if (structured && (exception.Status is 400 or 422) &&
                         body.Contains("response_format", StringComparison.OrdinalIgnoreCase) &&
                         (body.Contains("unsupported", StringComparison.OrdinalIgnoreCase) ||
                          body.Contains("not supported", StringComparison.OrdinalIgnoreCase) ||
                          body.Contains("does not support", StringComparison.OrdinalIgnoreCase) ||
                          body.Contains("unknown field", StringComparison.OrdinalIgnoreCase)))
                {
                    this.nativeForSchema = true;
                }
                else
                {
                    throw;
                }

                PluginRuntimeLog.Debug(
                    this.pluginLog,
                    $"Ollama rejected {ChatRoute} (HTTP {exception.Status}); using {NativeRoute}.");
                usedFallback = true;
            }
        }

        var request = new JObject { ["model"] = this.model, ["prompt"] = prompt, ["stream"] = false };
        if (structured)
        {
            request["format"] = JObject.Parse(StructuredDialogueOpenAiToolHelper.BuildFunctionParametersSchemaJson());
        }

        if (temperature.HasValue)
        {
            request["options"] = new JObject { ["temperature"] = temperature.Value };
        }

        var json = request.ToString(Newtonsoft.Json.Formatting.None);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        onDispatch?.Invoke(NativeRoute, json.Length);
        using var response = await this.httpClient.PostAsync(this.endpoint + NativeRoute, content).ConfigureAwait(false);
        var responseText = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!response.IsSuccessStatusCode && temperature.HasValue)
        {
            await this.LearnTemperatureFailureAsync((int)response.StatusCode, responseText).ConfigureAwait(false);
        }

        response.EnsureSuccessStatusCode();
        return (JObject.Parse(responseText)["response"]?.ToString(), usedFallback);
    }

    /// <summary>Records a sanitized provider failure for a request that included temperature.</summary>
    private async Task LearnTemperatureFailureAsync(int status, string responseText)
    {
        var learning = await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
            this.capabilityScope,
            LlmCapabilityParameterName.Temperature,
            status,
            responseText);
        PluginRuntimeLog.Debug(
            this.pluginLog,
            $"Capability learning: promoted={learning.RulePromoted}, kind={learning.FailureKind}");
    }
}

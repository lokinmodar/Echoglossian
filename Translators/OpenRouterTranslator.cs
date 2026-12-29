// <copyright file="OpenRouterTranslator.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.PluginUI.Helpers;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Helpers;

using Echoglossian.Translators.OpenAI;

namespace Echoglossian.Translators;

public class OpenRouterTranslator : ITranslator, IDialogueContextAwareTranslator
{
    private readonly OpenAiCompatibleTranslationClient sdk;
    private readonly LlmCapabilityScope capabilityScope;
    private const string DefaultModel = "mistral";
    private const string DefaultOpenRouterUrl = "https://openrouter.ai/api/v1/";
    private readonly string apiKey;
    private readonly HttpClient httpClient;
    private readonly string model;
    private readonly string openRouterUrl;
    private readonly IPluginLog pluginLog;

    private readonly string promptTemplate;
    private readonly float temperature;
    private readonly ConcurrentTranslationRequestCache<StructuredDialogueTranslationResponse?> translationCache = new();

    public OpenRouterTranslator(IPluginLog pluginLog, Config config)
        : this(pluginLog, config, null)
    {
    }

    /// <summary>Creates the provider with an optional HTTP transport.</summary>
    internal OpenRouterTranslator(IPluginLog pluginLog, Config config, HttpClient? transport)
    {
        this.pluginLog = pluginLog;
        this.model = string.IsNullOrWhiteSpace(config.OpenRouterModel)
            ? DefaultModel
            : config.OpenRouterModel!;
        this.temperature = config.OpenRouterTemperature;
        this.apiKey = config.OpenRouterApiKey ?? string.Empty;
        this.openRouterUrl = string.IsNullOrWhiteSpace(config.OpenRouterBaseUrl)
            ? DefaultOpenRouterUrl
            : config.OpenRouterBaseUrl!;
        this.capabilityScope = LlmCapabilityPolicyService.CreateScope(
            Echoglossian.TransEngines.OpenRouter,
            "OpenRouter",
            this.openRouterUrl,
            this.model);
        this.promptTemplate = string.IsNullOrWhiteSpace(config.OpenRouterPrompt)
            ? PromptTemplateManager.GetDefaultPrompt(Echoglossian.PromptType.OpenRouter)
            : config.OpenRouterPrompt;

        if (string.IsNullOrWhiteSpace(this.apiKey))
        {
            PluginRuntimeLog.Warning(
                this.pluginLog,
                Resources
                    .APIKeyIsEmptyOrInvalidChatGPTTranslationWillNotBeAvailable);
        }

        this.httpClient = transport ?? new HttpClient();

        this.httpClient.BaseAddress ??= new Uri(this.openRouterUrl.TrimEnd('/') + "/");
        this.sdk = new OpenAiCompatibleTranslationClient(this.httpClient, this.apiKey, this.capabilityScope, this.temperature,
            this.pluginLog, config.UseLiveOpenRouterModelList ? config.GetSavedReasoningEffort(this.capabilityScope) : null);
        this.httpClient.DefaultRequestHeaders.Add(
            "Authorization",
            $"Bearer {this.apiKey}");
        this.httpClient.DefaultRequestHeaders.Add(
            "HTTP-Referer",
            "https://github.com/lokinmodar/Echoglossian"); // Optional but recommended
        this.httpClient.DefaultRequestHeaders.Add(
            "X-Title",
            "Echoglossian Plugin");
    }

    public string Translate(
        string text,
        string sourceLanguage,
        string targetLanguage)
    {
        return this.TranslateAsync(text, sourceLanguage, targetLanguage)
            .GetAwaiter().GetResult() ?? string.Empty;
    }

    public async Task<string?> TranslateAsync(
        string text,
        string sourceLanguage,
        string targetLanguage)
    {
        var result = await this.TranslateCachedAsync(text, sourceLanguage, targetLanguage, null).ConfigureAwait(false);
        return result?.TextTranslated;
    }

    /// <inheritdoc />
    public async Task<string?> TranslateAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext dialogueContext)
    {
        var result = await this.TranslateDialogueAsync(text, sourceLanguage, targetLanguage, dialogueContext).ConfigureAwait(false);
        return result?.TextTranslated;
    }

    /// <inheritdoc />
    public Task<StructuredDialogueTranslationResponse?> TranslateDialogueAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext dialogueContext)
    {
        return this.TranslateCachedAsync(text, sourceLanguage, targetLanguage,
            DialogueContextPromptHelper.HasUsableDialogueContext(dialogueContext) ? dialogueContext : null);
    }

    /// <summary>Shares accepted completions and in-flight requests across projections of the same payload.</summary>
    private async Task<StructuredDialogueTranslationResponse?> TranslateCachedAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext? dialogueContext)
    {
        if (string.IsNullOrWhiteSpace(this.apiKey))
        {
            return new StructuredDialogueTranslationResponse(string.Empty, Resources.ChatGPTTranslationUnavailablePleaseCheckYourAPIKey);
        }

        var cacheKey = dialogueContext is { } context
            ? DialogueContextPromptHelper.BuildDialogueContextCacheKey(text, sourceLanguage, targetLanguage, context)
            : $"{text}_{sourceLanguage}_{targetLanguage}";
        if (this.translationCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        return await this.translationCache.GetOrAddAsync(
            cacheKey,
            () => this.TranslateCoreAsync(text, sourceLanguage, targetLanguage, cacheKey, dialogueContext)).ConfigureAwait(false);
    }

    /// <summary>
    ///     Performs the actual OpenRouter translation request for one cache key.
    /// </summary>
    /// <param name="text">The text to translate.</param>
    /// <param name="sourceLanguage">The source language of the text.</param>
    /// <param name="targetLanguage">The target language for the translation.</param>
    /// <param name="cacheKey">The normalized cache key for this request.</param>
    /// <returns>The translated text or an error placeholder.</returns>
    private async Task<StructuredDialogueTranslationResponse?> TranslateCoreAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        string cacheKey,
        DialogueTranslationContext? dialogueContext = null)
    {
        try
        {
            StructuredDialogueTranslationResponse? translated = null;
            if (dialogueContext is { Mode: not StructuredDialogueMode.PlainText } context)
            {
                translated = await this.sdk.TryTranslateStructuredAsync(
                    this.promptTemplate, FixText(text), sourceLanguage, targetLanguage, context).ConfigureAwait(false);
            }

            if (translated == null)
            {
                if (dialogueContext?.Mode == StructuredDialogueMode.Structured)
                {
                    return null;
                }

                var prompt = this.BuildPrompt(text, sourceLanguage, targetLanguage, dialogueContext);
                var plainText = dialogueContext?.Mode == StructuredDialogueMode.Auto
                    ? await this.sdk.TranslatePlainFallbackAsync(prompt).ConfigureAwait(false)
                    : await this.sdk.TranslateAsync(prompt).ConfigureAwait(false);
                translated = PlainDialogueResponseHelper.Parse(plainText, dialogueContext);
            }

            if (translated is { } result && (dialogueContext?.CanCache(text, result.TextTranslated) ??
                TranslationResultGuard.IsPersistableTranslation(result.TextTranslated)))
            {
                this.translationCache.Remember(cacheKey, translated);
            }

            return translated;
        }
        catch (Exception ex)
        {
            return LlmProviderFailure.Report(this.pluginLog, "OpenRouter", ex);
        }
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

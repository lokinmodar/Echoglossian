// <copyright file="DeepSeekTranslator.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.PluginUI.Helpers;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Helpers;
using Echoglossian.Translators.OpenAI;

namespace Echoglossian.Translators;

/// <summary>Translates plain text and dialogue using DeepSeek's OpenAI-compatible API.</summary>
public class DeepSeekTranslator : ITranslator, IDialogueContextAwareTranslator
{
    private readonly OpenAiCompatibleTranslationClient? sdk;
    private readonly LlmCapabilityScope capabilityScope;
    private readonly string apiKey;
    private readonly string baseUrl;
    private readonly HttpClient? httpClient;
    private readonly string model;
    private readonly IPluginLog pluginLog;
    private readonly string promptTemplate;
    private readonly float temperature = 0.1f;
    private readonly ConcurrentTranslationRequestCache<StructuredDialogueTranslationResponse?> translationCache = new();

    /// <summary>
    ///     Initializes a new instance of the <see cref="DeepSeekTranslator" /> class.
    /// </summary>
    /// <param name="pluginLog">The plugin log instance for logging purposes.</param>
    /// <param name="config">The configuration settings for the DeepSeekTranslator.</param>
    public DeepSeekTranslator(IPluginLog pluginLog, Config config)
        : this(pluginLog, config, null)
    {
    }

    /// <summary>Creates the provider with an optional HTTP transport.</summary>
    internal DeepSeekTranslator(IPluginLog pluginLog, Config config, HttpClient? transport)
    {
        this.baseUrl = config.DeepSeekBaseUrl?.Trim() ?? "https://api.deepseek.com/v1";
        this.apiKey = config.DeepSeekTranslatorApiKey?.Trim() ?? string.Empty;
        this.model = config.DeepSeekModel?.Trim() ?? "deepseek-chat";
        this.capabilityScope = LlmCapabilityPolicyService.CreateScope(
            Echoglossian.TransEngines.DeepSeek,
            "DeepSeek",
            this.baseUrl,
            this.model);
        this.temperature = config.DeepSeekTemperature;
        this.promptTemplate = string.IsNullOrWhiteSpace(config.DeepSeekPrompt)
            ? PromptTemplateManager.GetDefaultPrompt(Echoglossian.PromptType.DeepSeek)
            : config.DeepSeekPrompt;
        this.pluginLog = pluginLog;

        if (string.IsNullOrWhiteSpace(this.apiKey))
        {
            PluginRuntimeLog.Warning(
                this.pluginLog,
                Resources
                    .APIKeyIsEmptyOrInvalidDeepSeekTranslationWillNotBeAvailable);
            this.httpClient = null;
        }
        else
        {
            try
            {
                this.httpClient = transport ?? new HttpClient();
                this.httpClient.BaseAddress ??= new Uri(this.baseUrl.TrimEnd('/') + "/");
                this.sdk = new OpenAiCompatibleTranslationClient(this.httpClient, this.apiKey,
                    this.capabilityScope, this.temperature, this.pluginLog, config.GetReasoningEffort(this.capabilityScope));
                this.httpClient.DefaultRequestHeaders.Authorization =
                    new AuthenticationHeaderValue("Bearer", this.apiKey);
                this.httpClient.DefaultRequestHeaders.Accept.Add(
                    new MediaTypeWithQualityHeaderValue("application/json"));
            }
            catch (Exception ex)
            {
                PluginRuntimeLog.Error(
                    this.pluginLog,
                    $"Failed to initialize DeepSeek HTTP client ({LlmProviderFailure.Describe(ex)}).");
                if (transport == null)
                {
                    this.httpClient?.Dispose();
                }

                this.httpClient = null;
            }
        }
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
        if (this.httpClient == null)
        {
            var unavailable = this.apiKey.Length == 0
                ? Resources.DeepSeekTranslationUnavailablePleaseCheckYourAPIKey
                : Resources.OpenAiCompatibleTranslationUnavailablePleaseCheckProviderConfiguration;
            return new StructuredDialogueTranslationResponse(string.Empty, unavailable);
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
    ///     Performs the actual DeepSeek translation request for one cache key.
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
                translated = await this.sdk!.TryTranslateStructuredAsync(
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
                    ? await this.sdk!.TranslatePlainFallbackAsync(prompt).ConfigureAwait(false)
                    : await this.sdk!.TranslateAsync(prompt).ConfigureAwait(false);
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
            return LlmProviderFailure.Report(this.pluginLog, "DeepSeek", ex);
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

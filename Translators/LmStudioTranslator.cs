// <copyright file="LmStudioTranslator.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.PluginUI.Helpers;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Helpers;

using Echoglossian.Translators.OpenAI;

namespace Echoglossian.Translators;

/// <summary>
///     Translator implementation for LM Studio, using OpenAI-compatible local API.
/// </summary>
public class LmStudioTranslator : ITranslator, IDialogueContextAwareTranslator
{
    private readonly OpenAiCompatibleTranslationClient sdk;
    private readonly LlmCapabilityScope capabilityScope;
    private readonly HttpClient httpClient;
    private readonly string model;
    private readonly IPluginLog pluginLog;
    private readonly string prompt;
    private readonly float temperature;
    private readonly ConcurrentTranslationRequestCache<StructuredDialogueTranslationResponse?> translationCache = new();

    /// <summary>
    ///     Initializes a new instance of the <see cref="LmStudioTranslator" /> class.
    /// </summary>
    /// <param name="pluginLog">Plugin log for diagnostic output.</param>
    /// <param name="config">User configuration containing model and credentials.</param>
    public LmStudioTranslator(IPluginLog pluginLog, Config config)
        : this(pluginLog, config, null)
    {
    }

    /// <summary>Creates the provider with an optional HTTP transport.</summary>
    internal LmStudioTranslator(IPluginLog pluginLog, Config config, HttpClient? transport)
    {
        this.pluginLog = pluginLog;
        this.model = config.LmStudioModel;
        this.temperature = config.LmStudioTemperature;
        this.prompt = string.IsNullOrWhiteSpace(config.LmStudioPrompt)
            ? PromptTemplateManager.GetDefaultPrompt(Echoglossian.PromptType.LmStudio)
            : config.LmStudioPrompt;

        var baseUrl = config.LmStudioBaseUrl?.TrimEnd('/') ??
                      "http://localhost:1234/v1";
        this.capabilityScope = LlmCapabilityPolicyService.CreateScope(
            Echoglossian.TransEngines.LmStudio,
            "LmStudio",
            baseUrl,
            this.model);
        this.httpClient = transport ?? new HttpClient();

        if (config.UseLmStudioAuth &&
            !string.IsNullOrWhiteSpace(config.LmStudioApiKey))
        {
            this.httpClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", config.LmStudioApiKey);
        }

        this.httpClient.BaseAddress ??= new Uri(baseUrl.TrimEnd('/') + "/");
        this.sdk = new OpenAiCompatibleTranslationClient(this.httpClient,
            config.UseLmStudioAuth ? config.LmStudioApiKey : null, this.capabilityScope, this.temperature, this.pluginLog);

        this.httpClient.DefaultRequestHeaders.Add(
            "User-Agent",
            "Echoglossian LmStudio Client");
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
        if (!dialogueContext.HasValue && string.IsNullOrWhiteSpace(text))
        {
            return new StructuredDialogueTranslationResponse(string.Empty, string.Empty);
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
    ///     Performs the actual LM Studio translation request for one cache key.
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
                    this.prompt, FixText(text), sourceLanguage, targetLanguage, context).ConfigureAwait(false);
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
                if (string.IsNullOrWhiteSpace(plainText))
                {
                    PluginRuntimeLog.Warning(this.pluginLog, "LmStudio returned empty translation.");
                    return null;
                }

                translated = PlainDialogueResponseHelper.Parse(plainText, dialogueContext, fixText: true);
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
            return LlmProviderFailure.Report(this.pluginLog, "LM Studio", ex);
        }
    }

    private string BuildPrompt(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext? dialogueContext = null)
    {
        var fixedText = FixText(text);
        var prompt = this.prompt.Replace("{text}", fixedText)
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
}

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
        DialogueTranslationContext dialogueContext,
        CancellationToken cancellationToken = default)
    {
        return this.TranslateCachedAsync(text, sourceLanguage, targetLanguage,
            DialogueContextPromptHelper.HasUsableDialogueContext(dialogueContext) ? dialogueContext : null, cancellationToken);
    }

    /// <summary>Shares accepted completions and in-flight requests across projections of the same payload.</summary>
    private async Task<StructuredDialogueTranslationResponse?> TranslateCachedAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        DialogueTranslationContext? dialogueContext,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(this.apiKey))
        {
            return new StructuredDialogueTranslationResponse(string.Empty, Resources.ChatGPTTranslationUnavailablePleaseCheckYourAPIKey);
        }

        return await this.sdk.TranslateCachedAsync(
            this.promptTemplate, text, sourceLanguage, targetLanguage, dialogueContext, cancellationToken).ConfigureAwait(false);
    }
}

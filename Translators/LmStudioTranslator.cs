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
        this.sdk = new OpenAiCompatibleTranslationClient(
            this.httpClient,
            config.UseLmStudioAuth ? config.LmStudioApiKey : null,
            this.capabilityScope,
            this.temperature,
            this.pluginLog);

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
        if (!dialogueContext.HasValue && string.IsNullOrWhiteSpace(text))
        {
            return new StructuredDialogueTranslationResponse(string.Empty, string.Empty);
        }

        return await this.sdk.TranslateCachedAsync(
            this.prompt, text, sourceLanguage, targetLanguage, dialogueContext, cancellationToken).ConfigureAwait(false);
    }
}

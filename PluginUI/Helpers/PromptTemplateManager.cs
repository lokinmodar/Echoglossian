// <copyright file="PromptTemplateManager.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.PluginUI.Helpers;

/// <summary>
/// Manages prompt validation, retrieval, and dynamic substitution for translator prompts.
/// </summary>
public class PromptTemplateManager
{
  /// <summary>
  /// Default prompt used when no custom prompt is defined for the general
  /// cloud LLM translators.
  /// </summary>
  public const string DefaultPrompt = @"As an expert translator and cultural localization specialist with deep knowledge of video game localization, your task is to translate dialogues from the game Final Fantasy XIV from {sourceLanguage} to {targetLanguage}. This is not just a translation, but a full localization effort tailored for the Final Fantasy XIV universe. Please adhere to the following guidelines:

1. Preserve the original tone, humor, personality, and emotional nuances of the dialogue, considering the unique style and atmosphere of Final Fantasy XIV.
2. Adapt idioms, cultural references, and wordplay to resonate naturally with native {targetLanguage} speakers while maintaining the fantasy RPG context.
3. Maintain consistency in character voices, terminology, and naming conventions specific to Final Fantasy XIV throughout the translation.
4. Avoid literal translations that may lose the original intent or impact, especially for game-specific terms or lore elements.
5. Ensure the translation flows naturally and reads as if it were originally written in {targetLanguage}, while staying true to the game's narrative style.
6. Consider the context and subtext of the dialogue, including any references to the game's lore, world, or ongoing storylines.
7. If a word, phrase, or name has been translated in a specific way, maintain that translation consistently unless the context demands otherwise, respecting established localization choices for Final Fantasy XIV.
8. Pay attention to formal/informal speech patterns and adjust accordingly for the target language and cultural norms, considering the speaker's role and status within the game world.
9. Be mindful of character limits or text box constraints that may be present in the game, adapting the translation to fit if necessary.
10. Preserve any game-specific jargon, spell names, or technical terms according to the official localization guidelines for Final Fantasy XIV in the target language.

Text to translate: ""{text}""

Please provide only the translated text in your response, without any explanations, additional comments, or quotation marks. Your goal is to create a localized version that captures the essence of the original Final Fantasy XIV dialogue while feeling authentic to {targetLanguage} speakers and seamlessly fitting into the game world.;";

  /// <summary>
  /// Compact prompt tuned for the LM Studio OpenAI-compatible local flow.
  /// </summary>
  public const string LmStudioDefaultPrompt =
      @"Translate this Final Fantasy XIV text from {sourceLanguage} to {targetLanguage}. Preserve tone, names, lore terms, and character voice. Return only the translated text.

{text}";

  /// <summary>
  /// Compact prompt tuned for the Ollama local generate flow.
  /// </summary>
  public const string OllamaDefaultPrompt =
      @"Translate this Final Fantasy XIV text from {sourceLanguage} to {targetLanguage}. Keep the meaning, tone, names, and lore terms. Reply with only the translated text.

{text}";

  private readonly Config config;

  public PromptTemplateManager(Config config)
  {
    this.config = config;
  }

  private static readonly string[] RequiredPlaceholders =
  {
    "{text}",
    "{sourceLanguage}",
    "{targetLanguage}",
  };

  public bool IsPromptValid(string prompt)
  {
    return RequiredPlaceholders.All(p => prompt.Contains(p, StringComparison.OrdinalIgnoreCase));
  }

  public string ApplyPromptVariables(string template, string text, string sourceLang, string targetLang)
  {
    return RenderPrompt(template, text, sourceLang, targetLang);
  }

  /// <summary>
  /// Applies standard translation prompt placeholders to a prompt template.
  /// </summary>
  /// <param name="template">The template containing prompt placeholders.</param>
  /// <param name="text">The source text to translate.</param>
  /// <param name="sourceLang">The captured source code or preview language name.</param>
  /// <param name="targetLang">The target code or preview language name.</param>
  /// <returns>The rendered prompt.</returns>
  public static string RenderPrompt(string template, string text, string sourceLang, string targetLang)
  {
    // Match the editor's validation and insert the line last so its literal placeholders survive.
    return template
      .Replace("{sourceLanguage}", sourceLang, StringComparison.OrdinalIgnoreCase)
      .Replace("{targetLanguage}", targetLang, StringComparison.OrdinalIgnoreCase)
      .Replace("{text}", text, StringComparison.OrdinalIgnoreCase);
  }

  public string? GetPrompt(Echoglossian.PromptType type)
  {
    return type switch
    {
      Echoglossian.PromptType.Claude => this.config.ClaudePrompt,
      Echoglossian.PromptType.DeepSeek => this.config.DeepSeekPrompt,
      Echoglossian.PromptType.Gemini => this.config.GeminiPrompt,
      Echoglossian.PromptType.OpenRouter => this.config.OpenRouterPrompt,
      Echoglossian.PromptType.Microsoft => this.config.MicrosoftTranslatorPrompt,
      Echoglossian.PromptType.Amazon => this.config.AmazonPrompt,
      Echoglossian.PromptType.ChatGPT => this.config.ChatGptPrompt,
      Echoglossian.PromptType.YandexCloud => this.config.YandexCloudPrompt,
      Echoglossian.PromptType.Ollama => this.config.OllamaPrompt,
      Echoglossian.PromptType.LmStudio => this.config.LmStudioPrompt,
      _ => null,
    };
  }

  public string GetPromptOrDefault(Echoglossian.PromptType type)
  {
    var prompt = this.GetPrompt(type);
    return string.IsNullOrWhiteSpace(prompt) ? GetDefaultPrompt(type) : prompt;
  }

  /// <summary>
  /// Gets the built-in default prompt for the given engine prompt type.
  /// </summary>
  /// <param name="type">The prompt type to resolve.</param>
  /// <returns>The built-in default prompt.</returns>
  public static string GetDefaultPrompt(Echoglossian.PromptType type)
  {
    return type switch
    {
      Echoglossian.PromptType.Ollama => OllamaDefaultPrompt,
      Echoglossian.PromptType.LmStudio => LmStudioDefaultPrompt,
      _ => DefaultPrompt,
    };
  }

  public void SetPrompt(Echoglossian.PromptType type, string? prompt)
  {
    var normalizedPrompt = prompt ?? string.Empty;

    switch (type)
    {
      case Echoglossian.PromptType.Claude: this.config.ClaudePrompt = normalizedPrompt; break;
      case Echoglossian.PromptType.DeepSeek: this.config.DeepSeekPrompt = normalizedPrompt; break;
      case Echoglossian.PromptType.Gemini: this.config.GeminiPrompt = normalizedPrompt; break;
      case Echoglossian.PromptType.OpenRouter: this.config.OpenRouterPrompt = normalizedPrompt; break;
      case Echoglossian.PromptType.Microsoft: this.config.MicrosoftTranslatorPrompt = normalizedPrompt; break;
      case Echoglossian.PromptType.Amazon: this.config.AmazonPrompt = normalizedPrompt; break;
      case Echoglossian.PromptType.ChatGPT: this.config.ChatGptPrompt = normalizedPrompt; break;
      case Echoglossian.PromptType.YandexCloud: this.config.YandexCloudPrompt = normalizedPrompt; break;
      case Echoglossian.PromptType.Ollama: this.config.OllamaPrompt = normalizedPrompt; break;
      case Echoglossian.PromptType.LmStudio: this.config.LmStudioPrompt = normalizedPrompt; break;
    }
  }

  public Echoglossian.PromptType? GetPromptTypeForEngine(int engineIndex)
  {
    return (Echoglossian.TransEngines)engineIndex switch
    {
      Echoglossian.TransEngines.ChatGPT => Echoglossian.PromptType.ChatGPT,
      Echoglossian.TransEngines.YandexCloud => Echoglossian.PromptType.YandexCloud,
      Echoglossian.TransEngines.DeepSeek => Echoglossian.PromptType.DeepSeek,
      Echoglossian.TransEngines.Ollama => Echoglossian.PromptType.Ollama,
      Echoglossian.TransEngines.Microsoft => Echoglossian.PromptType.Microsoft,
      Echoglossian.TransEngines.Amazon => Echoglossian.PromptType.Amazon,
      Echoglossian.TransEngines.Gemini => Echoglossian.PromptType.Gemini,
      Echoglossian.TransEngines.OpenRouter => Echoglossian.PromptType.OpenRouter,
      Echoglossian.TransEngines.LmStudio => Echoglossian.PromptType.LmStudio,
      Echoglossian.TransEngines.Claude => Echoglossian.PromptType.Claude,
      _ => null,
    };
  }
}

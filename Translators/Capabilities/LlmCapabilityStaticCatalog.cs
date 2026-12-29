// <copyright file="LlmCapabilityStaticCatalog.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Translators.Ollama;
using Echoglossian.Translators.OpenRouter;

namespace Echoglossian.Translators.Capabilities;

/// <summary>
///     Provides committed conservative capability defaults by LLM engine.
/// </summary>
public static class LlmCapabilityStaticCatalog
{
  private const string OfficialOpenAiEndpoint = "https://api.openai.com/v1";
  private const string SolModel = "gpt-6.2-sol";
  private const string GeminiEndpoint = "https://generativelanguage.googleapis.com";
  private const string AnthropicEndpoint = "https://api.anthropic.com";
  private static readonly string[] DeepSeekEfforts = ["none", "low", "high", "max"];
  private static readonly string[] GeminiFlashEfforts = ["minimal", "low", "medium", "high"];
  private static readonly string[] Claude46Efforts = ["low", "medium", "high", "max"];
  private static readonly string[] Claude47Efforts = ["low", "medium", "high", "xhigh", "max"];

  // Only include levels supported on both the text and structured routes of each SDK.
  private static readonly Dictionary<LlmCapabilityScope, string[]> Efforts = new()
  {
    [new(Echoglossian.TransEngines.ChatGPT, "OpenAI", OfficialOpenAiEndpoint, SolModel)] = ["low", "medium", "high", "xhigh"],
    [new(Echoglossian.TransEngines.DeepSeek, "DeepSeek", "https://api.deepseek.com", "deepseek-flash")] = DeepSeekEfforts,
    [new(Echoglossian.TransEngines.DeepSeek, "DeepSeek", "https://api.deepseek.com/v1", "deepseek-flash")] = DeepSeekEfforts,
    [new(Echoglossian.TransEngines.DeepSeek, "DeepSeek", "https://api.deepseek.com", "deepseek-v4-pro")] = DeepSeekEfforts,
    [new(Echoglossian.TransEngines.DeepSeek, "DeepSeek", "https://api.deepseek.com/v1", "deepseek-v4-pro")] = DeepSeekEfforts,
    [new(Echoglossian.TransEngines.Gemini, "Gemini", GeminiEndpoint, "gemini-3.1-pro-preview")] = ["low", "medium", "high"],
    [new(Echoglossian.TransEngines.Gemini, "Gemini", GeminiEndpoint, "gemini-3-flash-preview")] = GeminiFlashEfforts,
    [new(Echoglossian.TransEngines.Gemini, "Gemini", GeminiEndpoint, "gemini-3.1-flash-lite")] = GeminiFlashEfforts,
    [new(Echoglossian.TransEngines.Claude, "Anthropic", AnthropicEndpoint, "claude-opus-4-6")] = Claude46Efforts,
    [new(Echoglossian.TransEngines.Claude, "Anthropic", AnthropicEndpoint, "claude-sonnet-4-6")] = Claude46Efforts,
    [new(Echoglossian.TransEngines.Claude, "Anthropic", AnthropicEndpoint, "claude-opus-4-7")] = Claude47Efforts,
    [new(Echoglossian.TransEngines.Claude, "Anthropic", AnthropicEndpoint, "claude-opus-4-8")] = Claude47Efforts,
  };

  /// <summary>Identifies the DeepSeek models that enable thinking by default.</summary>
  internal static bool UsesDeepSeekReasoning(LlmCapabilityScope scope)
  {
    return scope.Engine == Echoglossian.TransEngines.DeepSeek && Efforts.ContainsKey(scope);
  }

  /// <summary>Identifies the OpenAI model and route verified with native response schemas.</summary>
  internal static bool UsesOpenAiResponseSchema(LlmCapabilityScope scope)
  {
    return scope is { Engine: Echoglossian.TransEngines.ChatGPT, ProviderScope: "OpenAI", ModelId: SolModel } &&
        string.Equals(scope.EndpointScope, OfficialOpenAiEndpoint, StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>Gets supported wire values for the selected model unless a more specific rule disallows them.</summary>
  internal static ReadOnlySpan<string> GetReasoningEffortLevels(LlmCapabilityScope scope, LlmCapabilitySnapshot? snapshot = null)
  {
    ReadOnlySpan<string> levels = scope.Engine switch
    {
      Echoglossian.TransEngines.Ollama => OllamaModelManager.GetReasoningEffortLevels(scope),
      Echoglossian.TransEngines.OpenRouter => OpenRouterModelManager.GetReasoningEffortLevels(scope),
      _ => Efforts.GetValueOrDefault(scope),
    };

    return !levels.IsEmpty && (snapshot ?? LlmCapabilityPolicyService.GetSnapshot(scope))
        .AllowsDiscoveredValue(LlmCapabilityParameterName.ReasoningEffort)
        ? levels
        : [];
  }

  /// <summary>
  ///     Gets the static capability definitions for an engine.
  /// </summary>
  /// <param name="engine">The translation engine.</param>
  /// <returns>The static capability definitions for <paramref name="engine" />.</returns>
  internal static IEnumerable<LlmCapabilityRuleDefinition> GetDefinitions(
      Echoglossian.TransEngines engine)
  {
    foreach (var scope in Efforts.Keys)
    {
      if (scope.Engine != engine)
      {
        continue;
      }

      yield return LlmCapabilityRuleDefinition.ExactModel(
          scope.Engine.ToString(),
          scope.ProviderScope,
          scope.EndpointScope,
          scope.ModelId,
          LlmCapabilityParameterName.ReasoningEffort,
          LlmCapabilitySupportState.Supported,
          source: "StaticDefault",
          reason: "The provider supports model-specific effort settings for dialogue and plain text.");
    }

    if (engine == Echoglossian.TransEngines.ChatGPT)
    {
      yield return LlmCapabilityRuleDefinition.FamilyPrefix(
          "ChatGPT",
          "OpenAI",
          "https://api.openai.com/v1",
          "gpt-5.6-",
          LlmCapabilityParameterName.Temperature,
          LlmCapabilitySupportState.Unsupported,
          omitWhenDefaultOnly: true,
          reason: "OpenAI chat-completions reasoning models accept only the implicit default temperature.");

      yield return LlmCapabilityRuleDefinition.FamilyPrefix(
          "ChatGPT",
          "OpenAI",
          "https://api.openai.com/v1",
          "gpt-5.6-",
          LlmCapabilityParameterName.ReasoningEffort,
          LlmCapabilitySupportState.Unsupported,
          reason: "OpenAI chat-completions tool calls require reasoning_effort=none for gpt-5.6 models.");
    }

    if (engine == Echoglossian.TransEngines.Gemini)
    {
      yield return LlmCapabilityRuleDefinition.FamilyPrefix(
          "Gemini",
          "Gemini",
          GeminiEndpoint,
          "gemini-3",
          LlmCapabilityParameterName.Temperature,
          LlmCapabilitySupportState.Unsupported,
          omitWhenDefaultOnly: true,
          reason: "Gemini 3 generation requests omit unsupported sampling parameters.");
    }
  }
}

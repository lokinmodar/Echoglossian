// <copyright file="LlmCapabilityStaticCatalog.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.Translators.Capabilities;

/// <summary>
///     Provides committed conservative capability defaults by LLM engine.
/// </summary>
public static class LlmCapabilityStaticCatalog
{
  private const string OfficialOpenAiEndpoint = "https://api.openai.com/v1";
  private const string SolModel = "gpt-6.2-sol";
  private static readonly string[] SolReasoningEffortLevels = ["low", "medium", "high", "xhigh"];

  /// <summary>Identifies the OpenAI model and route verified with native response schemas.</summary>
  internal static bool UsesOpenAiResponseSchema(LlmCapabilityScope scope)
  {
    return scope is { Engine: Echoglossian.TransEngines.ChatGPT, ProviderScope: "OpenAI", ModelId: SolModel } &&
        string.Equals(scope.EndpointScope, OfficialOpenAiEndpoint, StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>Gets the wire values verified for both plain and structured Chat Completions.</summary>
  internal static ReadOnlySpan<string> GetReasoningEffortLevels(LlmCapabilityScope scope, LlmCapabilitySnapshot? snapshot = null)
  {
    if (UsesOpenAiResponseSchema(scope) &&
        (snapshot ?? LlmCapabilityPolicyService.GetSnapshot(scope)).GetDecision(LlmCapabilityParameterName.ReasoningEffort) is
        { SupportState: LlmCapabilitySupportState.Supported, OmitWhenDefaultOnly: false })
    {
      return SolReasoningEffortLevels;
    }

    return [];
  }


  /// <summary>
  ///     Gets the static capability definitions for an engine.
  /// </summary>
  /// <param name="engine">The translation engine.</param>
  /// <returns>The static capability definitions for <paramref name="engine" />.</returns>
  internal static IEnumerable<LlmCapabilityRuleDefinition> GetDefinitions(
      Echoglossian.TransEngines engine)
  {
    if (engine == Echoglossian.TransEngines.ChatGPT)
    {
      yield return LlmCapabilityRuleDefinition.ExactModel(
          "ChatGPT",
          "OpenAI",
          OfficialOpenAiEndpoint,
          SolModel,
          LlmCapabilityParameterName.ReasoningEffort,
          LlmCapabilitySupportState.Supported,
          reason: "OpenAI Chat Completions accepts low, medium, high and xhigh for this model.");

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
          "https://generativelanguage.googleapis.com",
          "gemini-3",
          LlmCapabilityParameterName.Temperature,
          LlmCapabilitySupportState.Unsupported,
          omitWhenDefaultOnly: true,
          reason: "Gemini 3 generation requests omit unsupported sampling parameters.");
    }
  }
}

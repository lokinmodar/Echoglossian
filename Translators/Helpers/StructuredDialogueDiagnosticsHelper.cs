// <copyright file="StructuredDialogueDiagnosticsHelper.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Text.RegularExpressions;

using Echoglossian.Translators.Capabilities;

namespace Echoglossian.Translators.Helpers;

/// <summary>
///     Formats standardized structured-dialogue downgrade diagnostics without
///     leaking secrets into runtime logs.
/// </summary>
public static partial class StructuredDialogueDiagnosticsHelper
{
    private const string Redacted = "[redacted]";

    /// <summary>
    ///     Distinguishes a text retry from a terminal structured failure.
    /// </summary>
    /// <param name="providerName">The provider family name.</param>
    /// <param name="modelName">The selected model name when known.</param>
    /// <param name="capability">The structured capability attempted.</param>
    /// <param name="stage">The downgrade stage such as validation or exception.</param>
    /// <param name="failureReason">The failure reason or message.</param>
    /// <param name="statusCode">The HTTP status code when available.</param>
    /// <param name="responseExcerpt">Only its presence is recorded. The response may contain private text.</param>
    /// <param name="endpointScope">The effective provider endpoint identity.</param>
    /// <param name="route">The provider request route when known.</param>
    /// <param name="capabilityDecisionTokens">The effective capability decision tokens.</param>
    /// <param name="glossaryApplied">Whether glossary entries were included.</param>
    /// <param name="willRetryAsText">Whether the caller will issue a plain text request.</param>
    /// <returns>The formatted diagnostic message.</returns>
    public static string FormatStructuredFallbackMessage(
        string providerName,
        string? modelName,
        StructuredDialogueProviderCapability capability,
        string stage,
        string failureReason,
        int? statusCode = null,
        string? responseExcerpt = null,
        string? endpointScope = null,
        string? route = null,
        IReadOnlyList<string>? capabilityDecisionTokens = null,
        bool? glossaryApplied = null,
        bool willRetryAsText = true)
    {
        var parts = new List<string>
        {
            willRetryAsText ? "structured-fallback" : "structured-failure",
            $"provider={providerName}",
            $"capability={FormatCapability(capability)}",
            $"stage={NormalizeToken(stage)}",
            $"reason={FormatFailureReason(stage, failureReason)}",
        };

        if (!string.IsNullOrWhiteSpace(modelName))
        {
            parts.Add($"model={SanitizeIdentifier(modelName)}");
        }

        if (!string.IsNullOrWhiteSpace(endpointScope))
        {
            parts.Add($"endpointScope={SanitizeEndpointScope(endpointScope)}");
        }

        if (!string.IsNullOrWhiteSpace(route))
        {
            parts.Add($"route={NormalizeToken(route)}");
        }

        if (capabilityDecisionTokens is not null)
        {
            parts.Add($"capabilityDecisions={string.Join("|", capabilityDecisionTokens)}");
        }

        if (glossaryApplied.HasValue)
        {
            parts.Add($"glossaryApplied={glossaryApplied.Value.ToString().ToLowerInvariant()}");
        }

        if (statusCode.HasValue)
        {
            parts.Add($"status={statusCode.Value}");
        }

        if (!string.IsNullOrEmpty(responseExcerpt))
        {
            parts.Add($"excerpt={Redacted}");
        }

        return string.Join(", ", parts);
    }

    /// <summary>Uses the existing capability labels understood by support tools.</summary>
    private static string FormatCapability(StructuredDialogueProviderCapability capability)
    {
        return capability switch
        {
            StructuredDialogueProviderCapability.JsonSchema => "json-schema",
            StructuredDialogueProviderCapability.JsonObject => "json-object",
            StructuredDialogueProviderCapability.PlainTextGlossary => "plain-text-glossary",
            _ => "disabled",
        };
    }

    /// <summary>Retains plugin failure codes without copying provider messages into a diagnostic.</summary>
    private static string FormatFailureReason(string stage, string? failureReason)
    {
        if (string.Equals(
                NormalizeToken(stage),
                "exception",
                StringComparison.Ordinal))
        {
            return "provider-exception";
        }

        return failureReason switch
        {
            "invalid-structured-dialogue-json" or "missing-structured-dialogue-text" or
            "missing-structured-dialogue-speaker" or "non-persistable-structured-result" or
            "unknown-structured-dialogue-failure" or "unsupported-structured-format" or
            "unsupported-parameter" or "bad-request" => failureReason,
            _ => "unknown",
        };
    }

    /// <summary>Normalizes fixed route and stage labels, including the model component of Gemini routes.</summary>
    private static string NormalizeToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "unknown";
        }

        if (SanitizeIdentifier(value) == Redacted)
        {
            return Redacted;
        }

        var normalized = NonTokenCharacterPattern().Replace(
            value.Trim().ToLowerInvariant(),
            "-");
        normalized = normalized.Trim('-');
        return string.IsNullOrWhiteSpace(normalized) ? "unknown" : normalized;
    }

    /// <summary>Excludes credentials, URLs and control characters in identifiers supplied by model catalogs.</summary>
    private static string SanitizeIdentifier(string? value)
    {
        return value is { Length: > 0 and <= 160 } && !value.Contains("://", StringComparison.Ordinal) &&
            IdentifierPattern().IsMatch(value) && !BearerTokenPattern().IsMatch(value)
            ? value : Redacted;
    }

    /// <summary>Reports only known public API roots. Private hosts and paths may themselves be sensitive.</summary>
    private static string SanitizeEndpointScope(string? endpointScope)
    {
        if (string.IsNullOrWhiteSpace(endpointScope))
        {
            return "unknown";
        }

        var endpoint = endpointScope.TrimEnd('/');
        return endpoint switch
        {
            "https://api.openai.com/v1" or "https://api.anthropic.com" or
            "https://generativelanguage.googleapis.com" or "https://openrouter.ai/api/v1" or
            "https://api.deepseek.com" or "https://api.deepseek.com/v1" => endpoint,
            _ => Redacted,
        };
    }

    [GeneratedRegex(@"\A[A-Za-z0-9._:/+-]+\z")]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex(@"\b(?:(?:sk|rk)-|AIza)[A-Za-z0-9_-]+\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenPattern();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonTokenCharacterPattern();

    /// <summary>
    ///     Builds a structured-dialogue request-start diagnostic.
    /// </summary>
    /// <param name="scope">The effective capability lookup scope.</param>
    /// <param name="route">The provider request route.</param>
    /// <param name="capability">The structured capability used for the request.</param>
    /// <param name="sessionNamespace">The dialogue session namespace.</param>
    /// <param name="priorTurns">The number of preceding dialogue turns.</param>
    /// <param name="glossaryCount">The number of glossary entries included.</param>
    /// <param name="speakerMetadataPresent">Whether speaker metadata was present.</param>
    /// <param name="addresseeMetadataPresent">Whether addressee metadata was present.</param>
    /// <param name="requestPromptLength">The generated prompt length.</param>
    /// <param name="requestJsonLength">The serialized request length when applicable.</param>
    /// <param name="promptPreview">The private prompt, omitted from diagnostics.</param>
    /// <param name="sourcePreview">The source line, omitted from diagnostics.</param>
    /// <param name="capabilityDecisionTokens">The effective capability decision tokens.</param>
    /// <returns>The formatted diagnostic message.</returns>
    public static string FormatStructuredStartMessage(
        LlmCapabilityScope scope,
        string route,
        StructuredDialogueProviderCapability capability,
        string sessionNamespace,
        int priorTurns,
        int glossaryCount,
        bool speakerMetadataPresent,
        bool addresseeMetadataPresent,
        int requestPromptLength,
        int? requestJsonLength,
        string promptPreview,
        string sourcePreview,
        IReadOnlyList<string> capabilityDecisionTokens)
    {
        var parts = new List<string>
        {
            "structured-start",
            $"provider={scope.ProviderScope}",
            $"endpointScope={SanitizeEndpointScope(scope.EndpointScope)}",
            $"route={NormalizeToken(route)}",
            $"model={SanitizeIdentifier(scope.ModelId)}",
            $"capability={FormatCapability(capability)}",
            $"sessionNamespace={NormalizeToken(sessionNamespace)}",
            $"priorTurns={priorTurns}",
            $"glossaryCount={glossaryCount}",
            $"glossaryApplied={(glossaryCount > 0).ToString().ToLowerInvariant()}",
            $"speakerMetadataPresent={speakerMetadataPresent.ToString().ToLowerInvariant()}",
            $"addresseeMetadataPresent={addresseeMetadataPresent.ToString().ToLowerInvariant()}",
            $"requestPromptLength={requestPromptLength}",
            $"promptPreview={Redacted}",
            $"sourcePreview={Redacted}",
            $"capabilityDecisions={string.Join("|", capabilityDecisionTokens)}",
        };

        if (requestJsonLength.HasValue)
        {
            parts.Add($"requestJsonLength={requestJsonLength.Value}");
        }

        return string.Join(", ", parts);
    }

    /// <summary>
    ///     Builds a structured-dialogue request-success diagnostic.
    /// </summary>
    /// <param name="scope">The effective capability lookup scope.</param>
    /// <param name="route">The provider request route.</param>
    /// <param name="capability">The structured capability used for the request.</param>
    /// <param name="glossaryApplied">Whether glossary entries were included.</param>
    /// <param name="rawPayloadLength">The raw provider payload length.</param>
    /// <param name="translatedLength">The extracted translation length.</param>
    /// <param name="rawPayloadPreview">The raw response, omitted from diagnostics.</param>
    /// <param name="translatedPreview">The translated line, omitted from diagnostics.</param>
    /// <returns>The formatted diagnostic message.</returns>
    public static string FormatStructuredSuccessMessage(
        LlmCapabilityScope scope,
        string route,
        StructuredDialogueProviderCapability capability,
        bool glossaryApplied,
        int rawPayloadLength,
        int translatedLength,
        string rawPayloadPreview,
        string translatedPreview)
    {
        return string.Join(", ", new[]
        {
            "structured-success",
            $"provider={scope.ProviderScope}",
            $"endpointScope={SanitizeEndpointScope(scope.EndpointScope)}",
            $"route={NormalizeToken(route)}",
            $"model={SanitizeIdentifier(scope.ModelId)}",
            $"capability={FormatCapability(capability)}",
            $"glossaryApplied={glossaryApplied.ToString().ToLowerInvariant()}",
            $"rawPayloadLength={rawPayloadLength}",
            $"translatedLength={translatedLength}",
            $"rawPayloadPreview={Redacted}",
            $"translatedPreview={Redacted}",
        });
    }
}

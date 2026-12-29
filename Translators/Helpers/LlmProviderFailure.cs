// <copyright file="LlmProviderFailure.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.ClientModel;

using Anthropic.Exceptions;

namespace Echoglossian.Translators.Helpers;

/// <summary>Extracts safe failure details from SDK exceptions that may contain credentials, prompts or provider responses.</summary>
internal static class LlmProviderFailure
{
    /// <summary>Returns a numeric HTTP status across the SDK and compatibility transports.</summary>
    internal static int? GetStatusCode(Exception exception)
    {
        return exception switch
        {
            ClientResultException { Status: > 0 } sdk => sdk.Status,
            AnthropicApiException anthropic => (int?)anthropic.StatusCode,
            Google.GenAI.ApiException gemini => gemini.StatusCode,
            HttpRequestException { StatusCode: { } status } => (int)status,
            _ => null,
        };
    }

    /// <summary>Builds a bounded label for errors, diagnostics and metrics without copying the SDK message.</summary>
    internal static string Describe(Exception exception)
    {
        if (GetStatusCode(exception) is int status && status > 0)
        {
            return $"HTTP {status}";
        }

        return exception switch
        {
            OperationCanceledException or TimeoutException => "Timeout",
            HttpRequestException => "Endpoint unavailable",
            _ => exception.GetType().Name,
        };
    }

    /// <summary>Reports a failed translation with a status recognized by the shared failure classifier.</summary>
    internal static StructuredDialogueTranslationResponse Report(IPluginLog log, string provider, Exception exception)
    {
        var failure = Describe(exception);
        PluginRuntimeLog.Error(log, $"{provider} translation failed ({failure}).");
        return new StructuredDialogueTranslationResponse(string.Empty, $"[{Resources.TranslationError} {failure}]");
    }
}

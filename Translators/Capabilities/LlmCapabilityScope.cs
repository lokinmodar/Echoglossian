// <copyright file="LlmCapabilityScope.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.Translators.Capabilities;

/// <summary>
///     Identifies the active engine, provider, endpoint, and model for a
///     capability lookup.
/// </summary>
/// <param name="Engine">The active translation engine.</param>
/// <param name="ProviderScope">The provider identity within the engine.</param>
/// <param name="EndpointScope">The endpoint identity within the provider.</param>
/// <param name="ModelId">The active model identifier.</param>
public readonly record struct LlmCapabilityScope(
    Echoglossian.TransEngines Engine,
    string ProviderScope,
    string EndpointScope,
    string ModelId)
{
    /// <summary>Identifies the verified OpenAI API root in the static catalog and persisted rules.</summary>
    internal const string OfficialOpenAiEndpoint = "https://api.openai.com/v1";

    /// <summary>Folds scheme and host case only for the official profile and its exact API path.</summary>
    internal string GetEndpointIdentity(string endpoint)
    {
        // URI reserialization would also collapse dot segments, escaped paths and explicit ports.
        return this.Engine == Echoglossian.TransEngines.ChatGPT && this.ProviderScope == "OpenAI" &&
            string.Equals(endpoint, OfficialOpenAiEndpoint, StringComparison.OrdinalIgnoreCase) &&
            endpoint.EndsWith("/v1", StringComparison.Ordinal)
            ? OfficialOpenAiEndpoint
            : endpoint;
    }

    /// <summary>Uses one identity for both static lookup and new capability observations.</summary>
    internal LlmCapabilityScope WithCanonicalEndpoint() =>
        this with { EndpointScope = this.GetEndpointIdentity(this.EndpointScope) };

    /// <summary>Requires a plain HTTP API root before using an endpoint in discovery or persisted capability data.</summary>
    internal static bool IsValidEndpoint(string? endpoint)
    {
        return Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;
    }
}

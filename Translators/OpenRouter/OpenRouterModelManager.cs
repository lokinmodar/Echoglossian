// <copyright file="OpenRouterModelManager.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Collections.Immutable;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.OpenAI;

namespace Echoglossian.Translators.OpenRouter;

/// <summary>Publishes the model identifiers and effort metadata returned by one OpenRouter endpoint.</summary>
public static class OpenRouterModelManager
{
    private static readonly HttpClient HttpClient = new();
    private static readonly string[] GatewayEfforts = ["max", "xhigh", "high", "medium", "low", "minimal", "none"];
    private static readonly Catalog Defaults = new(string.Empty, OpenRouterTextModelDefaults.PredefinedModels.ToImmutableArray(),
        ImmutableDictionary<string, ImmutableArray<string>>.Empty);
    private static Catalog current = Defaults;

    /// <summary>Gets a copy for callers using the original mutable model-list API.</summary>
    public static List<LlmTextModel> CurrentModelList => Volatile.Read(ref current).Models.ToList();

    /// <summary>Invalidates pending requests and clears all metadata from the previous endpoint.</summary>
    public static void ResetToDefault()
    {
        Volatile.Write(ref current, Defaults);
    }

    /// <summary>Requests model details using the existing live-list transport.</summary>
    public static Task RefreshAsync(
        string apiKey,
        string baseUrl,
        CancellationToken cancellationToken = default)
    {
        return RefreshAsync(apiKey, baseUrl, FetchModelsAsync, cancellationToken);
    }

    /// <summary>Gets the live list for the current settings without copying it on every draw.</summary>
    internal static IReadOnlyList<LlmTextModel> GetCurrentModelList(string baseUrl)
    {
        var snapshot = Volatile.Read(ref current);
        return snapshot.Endpoint == baseUrl.Trim().TrimEnd('/') ? snapshot.Models : Defaults.Models;
    }

    /// <summary>Returns only the levels explicitly advertised for this provider, endpoint and exact model.</summary>
    internal static ReadOnlySpan<string> GetReasoningEffortLevels(LlmCapabilityScope scope)
    {
        var snapshot = Volatile.Read(ref current);
        return scope is { Engine: Echoglossian.TransEngines.OpenRouter, ProviderScope: "OpenRouter" } &&
            snapshot.Endpoint == scope.EndpointScope && !string.IsNullOrEmpty(scope.ModelId) &&
            snapshot.Efforts.TryGetValue(scope.ModelId, out var levels) ? levels.AsSpan() : [];
    }

    /// <summary>Only an HTTP base URL without embedded credentials, query or fragment can be extended with /models.</summary>
    internal static bool IsValidEndpoint(string? baseUrl)
    {
        return Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;
    }

    /// <summary>Reads a single response and publishes it only if no reset or newer refresh superseded it.</summary>
    internal static async Task RefreshAsync(
        string apiKey,
        string baseUrl,
        Func<HttpRequestMessage, CancellationToken, Task<string?>> fetchModels,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(apiKey) || !IsValidEndpoint(baseUrl))
        {
            ResetToDefault();
            return;
        }

        var endpoint = baseUrl.Trim().TrimEnd('/');
        var pending = Defaults with { Endpoint = endpoint };
        Volatile.Write(ref current, pending);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{endpoint}/models");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", apiKey);

            var json = await fetchModels(request, cancellationToken).ConfigureAwait(false);
            if (json == null || JObject.Parse(json)["data"] is not JArray modelsArray)
            {
                return;
            }

            var models = new List<LlmTextModel>();
            var efforts = ImmutableDictionary.CreateBuilder<string, ImmutableArray<string>>(StringComparer.Ordinal);

            foreach (var item in modelsArray.OfType<JObject>())
            {
                if (item["id"] is not JValue { Value: string id } || string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                // Filter out non-text models
                if (id.Contains("dall-e") || id.Contains("tts") ||
                    id.Contains("embed") || id.Contains("whisper"))
                {
                    continue;
                }

                var displayName = $"🛰 {id}";
                var isTurbo = id.Contains("turbo") || id.Contains("flash");
                var isMini = id.Contains("mini");
                var supportsText = true;
                if (item["reasoning"] is JObject reasoning)
                {
                    var levels = ReadEfforts(reasoning);
                    if (!levels.IsEmpty)
                    {
                        efforts[id] = levels;
                    }
                }

                models.Add(
                    new LlmTextModel(
                        id,
                        displayName,
                        supportsText,
                        false,
                        isTurbo,
                        isMini,
                        false,
                        "OpenRouter"));
            }

            if (models.Count == 0)
            {
                return;
            }

            var discovered = new Catalog(endpoint, models.ToImmutableArray(), efforts.ToImmutable());
            cancellationToken.ThrowIfCancellationRequested();
            if (ReferenceEquals(Interlocked.CompareExchange(ref current, discovered, pending), pending))
            {
                await LlmCapabilityRefreshPromoter.PromoteDiscoveredModelsAsync(
                    Echoglossian.TransEngines.OpenRouter,
                    "OpenRouter",
                    endpoint,
                    models.Select(static model => model.Id).ToArray(),
                    DateTime.UtcNow,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // A failed request keeps the initial defaults. Do not invalidate a more recent endpoint.
        }
    }

    /// <summary>Fetches the existing models payload, preserving cancellation during request and response.</summary>
    private static async Task<string?> FetchModelsAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var response = await HttpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        return json;
    }

    /// <summary>Explicit null enables the gateway set. Missing or malformed effort metadata enables nothing.</summary>
    private static ImmutableArray<string> ReadEfforts(JObject reasoning)
    {
        var advertised = reasoning["supported_efforts"];
        if (advertised is not (JArray or { Type: JTokenType.Null }))
        {
            return [];
        }

        var mandatory = reasoning["mandatory"] is JValue { Value: true };
        return GatewayEfforts.Where(level => (!mandatory || level != "none") &&
            (advertised is not JArray allowed || allowed.Any(token => token.Type == JTokenType.String && (string?)token == level)))
            .ToImmutableArray();
    }

    /// <summary>Immutable projection shared by discovery, configuration drawing and concurrent translations.</summary>
    private sealed record Catalog(string Endpoint, IReadOnlyList<LlmTextModel> Models,
        ImmutableDictionary<string, ImmutableArray<string>> Efforts);
}

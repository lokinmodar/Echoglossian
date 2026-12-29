// <copyright file="OllamaModelManager.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Translators.OpenAI;
using Echoglossian.Translators.Capabilities;

namespace Echoglossian.Translators.Ollama;

/// <summary>Discovers installed Ollama models and the selected model's optional effort controls.</summary>
public static class OllamaModelManager
{
    private static readonly HttpClient DiscoveryClient = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly List<LlmTextModel> FallbackModels =
        OllamaTextModelDefaults.PredefinedModels;

    private static ModelList? modelList;
    private static ModelEfforts? selectedModel;

    /// <summary>Gets the last published list without enumerating a collection being changed by discovery.</summary>
    public static IReadOnlyList<LlmTextModel> CurrentModelList =>
        Volatile.Read(ref modelList)?.Models ?? FallbackModels;

    /// <summary>Refreshes the tag list without probing every installed model.</summary>
    public static Task RefreshAsync(
        string baseUrl,
        CancellationToken cancellationToken = default)
    {
        return RefreshAsync(baseUrl, DiscoveryClient, cancellationToken);
    }

    /// <summary>Loads the model list over the supplied discovery transport.</summary>
    internal static async Task RefreshAsync(string baseUrl, HttpClient client, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var endpoint = LlmCapabilityScope.RequireApiRoot(baseUrl);
            var previous = Volatile.Read(ref modelList);
            var pending = previous?.Endpoint == endpoint
                ? previous with { }
                : new ModelList(endpoint, FallbackModels, null);
            Volatile.Write(ref modelList, pending);
            var url = endpoint + "/api/tags";
            var response = await client.GetStringAsync(url, cancellationToken);
            var root = JObject.Parse(response);
            if (root["models"] is not JArray tags)
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var models = new List<LlmTextModel>();
            var tooltips = new Dictionary<string, string>();
            foreach (var item in tags.OfType<JObject>())
            {
                if (item["name"] is not JValue { Value: string name } ||
                    string.IsNullOrWhiteSpace(name) || tooltips.ContainsKey(name))
                {
                    continue;
                }

                var tier = name.Split(':')[0];
                models.Add(new LlmTextModel(name, $"🦙 {name}", true, false, false, false, name == "llama3", "Ollama", tier));
                tooltips[name] = $"🦙 Ollama model: {tier}";
            }

            cancellationToken.ThrowIfCancellationRequested();
            var result = models.Count == 0 ? null : new ModelList(endpoint, models, tooltips);
            if (ReferenceEquals(Interlocked.CompareExchange(ref modelList, result, pending), pending) && models.Count > 0)
            {
                await LlmCapabilityRefreshPromoter.PromoteDiscoveredModelsAsync(
                    Echoglossian.TransEngines.Ollama,
                    "Ollama",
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
        catch (Exception ex)
        {
            if (ex is UriFormatException)
            {
                ResetToDefault();
            }

            PluginRuntimeLog.Warning(
                $"[OllamaModelManager] Failed to fetch model list ({ex.GetType().Name}).");
        }
    }

    /// <summary>Reads named controls from the selected model, without loading it for inference.</summary>
    internal static async Task RefreshSelectedModelAsync(
        string baseUrl, string model, CancellationToken cancellationToken, HttpClient? transport = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var scope = LlmCapabilityPolicyService.CreateScope(Echoglossian.TransEngines.Ollama, "Ollama", baseUrl, model);
        if (scope.ModelId.Length == 0 || !LlmCapabilityScope.IsValidEndpoint(scope.EndpointScope))
        {
            Volatile.Write(ref selectedModel, null);
            return;
        }

        var pending = new ModelEfforts(scope, []);
        Volatile.Write(ref selectedModel, pending);
        try
        {
            using var content = new StringContent(
                new JObject { ["model"] = scope.ModelId }.ToString(Newtonsoft.Json.Formatting.None),
                Encoding.UTF8, "application/json");
            using var response = await (transport ?? DiscoveryClient).PostAsync(
                scope.EndpointScope + "/api/show", content, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (JObject.Parse(json)["thinking"] is not JObject thinking || thinking["values"] is not JArray values)
            {
                return;
            }

            // Boolean controls are not named effort levels. Never infer levels from the model name.
            var levels = values.Where(static item => item.Type == JTokenType.String)
                .Select(static item => item.ToString())
                .Where(static value => value is "none" or "minimal" or "low" or "medium" or "high" or "xhigh" or "max")
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            cancellationToken.ThrowIfCancellationRequested();
            // A newer selection or a reset on the UI thread takes precedence over this late response.
            Interlocked.CompareExchange(ref selectedModel, new ModelEfforts(scope, levels), pending);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or Newtonsoft.Json.JsonException)
        {
            // A failed capability probe must not discard the server's valid model list.
            PluginRuntimeLog.Debug($"[OllamaModelManager] Optional model metadata unavailable ({ex.GetType().Name}).");
        }
    }

    /// <summary>Returns only named levels advertised for the current server and model.</summary>
    internal static ReadOnlySpan<string> GetReasoningEffortLevels(LlmCapabilityScope scope)
    {
        var current = Volatile.Read(ref selectedModel);
        return current != null && current.Scope == scope ? current.Levels : [];
    }

    /// <summary>Discards both live snapshots when discovery is disabled.</summary>
    public static void ResetToDefault()
    {
        Volatile.Write(ref modelList, null);
        Volatile.Write(ref selectedModel, null);
    }

    /// <summary>Gets labels for the last successfully published list.</summary>
    public static Dictionary<string, string>? GetTooltips()
    {
        return Volatile.Read(ref modelList)?.Tooltips;
    }

    /// <summary>Publishes the models and labels together after a completed tag lookup.</summary>
    private sealed record ModelList(string Endpoint, List<LlmTextModel> Models, Dictionary<string, string>? Tooltips);

    /// <summary>Identifies one metadata lookup and the named controls it advertised.</summary>
    private sealed record ModelEfforts(LlmCapabilityScope Scope, string[] Levels);
}

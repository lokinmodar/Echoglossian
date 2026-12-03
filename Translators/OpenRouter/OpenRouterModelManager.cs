// <copyright file="OpenRouterModelManager.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Translators.OpenAI;
using Echoglossian.Translators.Capabilities;

namespace Echoglossian.Translators.OpenRouter;

public static class OpenRouterModelManager
{
    private static readonly HttpClient HttpClient = new();
    private static readonly object SyncLock = new();

    public static List<LlmTextModel> CurrentModelList { get; private set; } =
        OpenRouterTextModelDefaults.PredefinedModels;

    public static void ResetToDefault()
    {
        lock (SyncLock)
        {
            CurrentModelList = OpenRouterTextModelDefaults.PredefinedModels;
        }
    }

    public static async Task RefreshAsync(
        string apiKey,
        string baseUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey) ||
            string.IsNullOrWhiteSpace(baseUrl))
        {
            return;
        }

        try
        {
            var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{baseUrl.Trim().TrimEnd('/')}/models");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", apiKey);

            var response = await HttpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var root = JObject.Parse(json);
            var modelsArray = root["data"] as JArray;
            if (modelsArray == null)
            {
                return;
            }

            var models = new List<LlmTextModel>();

            foreach (var item in modelsArray)
            {
                var id = item["id"]?.ToString();
                if (string.IsNullOrWhiteSpace(id))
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

            lock (SyncLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (models.Count > 0)
                {
                    CurrentModelList = models;
                }
            }

            if (models.Count > 0)
            {
                await LlmCapabilityRefreshPromoter.PromoteDiscoveredModelsAsync(
                    Echoglossian.TransEngines.OpenRouter,
                    "OpenRouter",
                    baseUrl,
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
            ResetToDefault();
        }
    }
}

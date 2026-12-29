// <copyright file="LlmCapabilityPolicyServiceTests.DeepSeek.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using Echoglossian.Cache;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.DeepSeek;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Exercises DeepSeek's SDK and HTTP contracts without a live account.</summary>
public sealed partial class LlmCapabilityPolicyServiceTests
{
    /// <summary>Both reasoning models are selectable offline without changing the saved default.</summary>
    [Fact]
    public void DeepSeekOfflineModels_KeepLegacyDefaultAndIncludeReasoningModels()
    {
        var models = DeepSeekTextModelDefaults.PredefinedModels;
        Assert.Equal("deepseek-chat", Assert.Single(models, model => model.IsDefault).Id);
        Assert.Contains(models, model => model.Id == "deepseek-reasoner");
        Assert.Contains(models, model => model.Id == "deepseek-flash");
        Assert.Contains(models, model => model.Id == "deepseek-v4-pro");
    }

    /// <summary>Both SDK formats and the HTTP fallback honor the same provider and model setting.</summary>
    [Theory]
    [InlineData("deepseek-flash", "https://api.deepseek.com", null, null)]
    [InlineData("deepseek-flash", "https://api.deepseek.com/v1", "low", "low")]
    [InlineData("deepseek-v4-pro", "https://api.deepseek.com", "high", "high")]
    [InlineData("deepseek-v4-pro", "https://api.deepseek.com/v1/", "max", "max")]
    [InlineData("deepseek-flash", "https://api.deepseek.com/v1", "none", "none")]
    [InlineData("deepseek-chat", "https://api.deepseek.com/v1", "high", null)]
    [InlineData("deepseek-v4-pro", "https://proxy.example/v1", "high", null)]
    public async Task DeepSeekEffort_SerializedConsistentlyAcrossSdkAndRecovery(
        string model, string endpoint, string? selected, string? expected)
    {
        var config = new Config { DeepSeekBaseUrl = endpoint, DeepSeekModel = model, DeepSeekTranslatorApiKey = "synthetic" };
        var scope = LlmCapabilityPolicyService.CreateScope(Echoglossian.TransEngines.DeepSeek, "DeepSeek", endpoint, model);
        config.SetReasoningEffort(scope, selected);
        var handler = new DeepSeekCompletionHandler();
        using var transport = new HttpClient(handler);
        var translator = new DeepSeekTranslator(new NoOpPluginLog(), config, transport);
        var dialogue = new DialogueTranslationContext("Talk", "1", "Guide", []);

        Assert.Equal("Fique.", await translator.TranslateAsync("Stay.", "en", "pt"));
        Assert.Equal("Fique.", await translator.TranslateAsync("Stay.", "en", "pt", dialogue));

        Assert.Equal(new[] { false, true, false }, handler.Requests.Select(body => body.ContainsKey("response_format")));
        Assert.All(handler.Requests, body =>
        {
            Assert.Equal(model, (string?)body["model"]);
            Assert.Equal(expected is not null, body.ContainsKey("reasoning_effort"));
            Assert.Equal(expected, (string?)body["reasoning_effort"]);
            Assert.False(body.ContainsKey("thinking"));
        });
    }

    /// <summary>Only explicit non-thinking permits an otherwise supported temperature.</summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData("high", false)]
    [InlineData("none", true)]
    public async Task DeepSeekTemperature_RespectsThinkingMode(string? selected, bool usesTemperature)
    {
        const string model = "deepseek-flash";
        const string endpoint = "https://api.deepseek.com/v1";
        var scope = new LlmCapabilityScope(Echoglossian.TransEngines.DeepSeek, "DeepSeek", endpoint, model);
        var config = new Config
        {
            DeepSeekBaseUrl = endpoint, DeepSeekModel = model, DeepSeekTranslatorApiKey = "synthetic", DeepSeekTemperature = 0.5f,
        };
        config.SetReasoningEffort(scope, selected);
        var handler = new DeepSeekCompletionHandler();
        using var transport = new HttpClient(handler);
        var translator = new DeepSeekTranslator(new NoOpPluginLog(), config, transport);
        LlmCapabilityCacheManager.PublishRule(LlmCapabilityRuleDefinition.ExactModel(
            "DeepSeek", "DeepSeek", endpoint, model, LlmCapabilityParameterName.Temperature, LlmCapabilitySupportState.Supported));
        try
        {
            var dialogue = new DialogueTranslationContext("Talk", "1", "Guide", []);
            Assert.Equal("Fique.", await translator.TranslateAsync("Stay.", "en", "pt", dialogue));
            Assert.Equal(2, handler.Requests.Count);
            Assert.All(handler.Requests, body =>
            {
                Assert.Equal(usesTemperature, body.ContainsKey("temperature"));
                Assert.Equal(usesTemperature ? 0.5f : (float?)null, (float?)body["temperature"]);
            });
        }
        finally
        {
            LlmCapabilityCacheManager.Clear();
        }
    }

    /// <summary>SDK and recovery failures disable effort on later requests without a second inference for the failed parameter.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeepSeekEffort_RejectedParameterIsOmittedOnNextRequest(bool rejectFallback)
    {
        await this.WithTemporaryConfigurationDirectoryAsync(async _ =>
        {
            const string endpoint = "https://api.deepseek.com/v1";
            const string model = "deepseek-flash";
            var scope = new LlmCapabilityScope(Echoglossian.TransEngines.DeepSeek, "DeepSeek", endpoint, model);
            var config = new Config { DeepSeekBaseUrl = endpoint, DeepSeekModel = model, DeepSeekTranslatorApiKey = "synthetic" };
            config.SetReasoningEffort(scope, "low");
            var failureIndex = rejectFallback ? 2 : 1;
            var handler = new DeepSeekCompletionHandler(failureIndex);
            using var transport = new HttpClient(handler);
            var translator = new DeepSeekTranslator(new NoOpPluginLog(), config, transport);
            var dialogue = new DialogueTranslationContext("BattleTalk", "1", "Guard", []);

            var rejected = await translator.TranslateAsync("Stay.", "en", "pt", dialogue);

            Assert.False(TranslationResultGuard.IsPersistableTranslation(rejected));
            Assert.Equal(failureIndex, handler.Requests.Count);
            Assert.Equal("low", (string?)handler.Requests[^1]["reasoning_effort"]);
            Assert.Equal(LlmCapabilitySupportState.Unsupported,
                LlmCapabilityPolicyService.GetSnapshot(scope).GetDecision(LlmCapabilityParameterName.ReasoningEffort).SupportState);
            Assert.Equal("Fique.", await translator.TranslateAsync("Stay here.", "en", "pt"));
            Assert.False(handler.Requests[^1].ContainsKey("reasoning_effort"));
            Assert.Equal("low", Assert.Single(config.ReasoningEffortByModel).Value);
        });
    }

    /// <summary>Deliberately returns unstructured text for a JSON request to exercise the real recovery path.</summary>
    private sealed class DeepSeekCompletionHandler(int rejectAt = 0) : HttpMessageHandler
    {
        /// <summary>Gets the serialized bodies in dispatch order.</summary>
        internal List<JObject> Requests { get; } = [];

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.Requests.Add(JObject.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)));
            if (this.Requests.Count == rejectAt)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":{"message":"Unsupported parameter: reasoning_effort."}}"""),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"id":"test","created":1,"model":"test","object":"chat.completion","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"Fique."}}]}
                    """),
            };
        }
    }
}

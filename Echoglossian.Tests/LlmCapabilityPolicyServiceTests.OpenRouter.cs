// <copyright file="LlmCapabilityPolicyServiceTests.OpenRouter.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.OpenRouter;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Verifies OpenRouter model discovery, SDK requests and compatibility recovery without an account.</summary>
public sealed partial class LlmCapabilityPolicyServiceTests
{
    private const string RouterEndpoint = "https://openrouter.ai/api/v1";
    private const string RouterCatalog = """
        {"data":[
          {"id":"test/limited","reasoning":{"supported_efforts":["high","fake","high","low","none",2],"mandatory":true}},
          {"id":"test/all","reasoning":{"supported_efforts":null,"mandatory":false}},
          {"id":"test/required","reasoning":{"supported_efforts":null,"mandatory":true}},
          {"id":"test/missing","reasoning":{"mandatory":false}},
          {"id":"test/empty","reasoning":{"supported_efforts":[]}},
          {"id":"test/malformed","reasoning":{"supported_efforts":"high"}},
          {"id":"openrouter/auto"}
        ]}
        """;

    private static readonly LlmCapabilityScope RouterScope =
        new(Echoglossian.TransEngines.OpenRouter, "OpenRouter", RouterEndpoint, "test/all");

    /// <summary>Reads levels from the same GET as model discovery and isolates metadata by endpoint, provider and ID.</summary>
    [Fact]
    public async Task OpenRouterDiscovery_UsesOnlyAdvertisedEffortsForCurrentScope()
    {
        var requests = new List<(HttpMethod Method, string? Uri)>();
        try
        {
            await OpenRouterModelManager.RefreshAsync("synthetic", RouterEndpoint + "/", (request, _) =>
            {
                requests.Add((request.Method, request.RequestUri?.AbsoluteUri));
                return Task.FromResult<string?>(RouterCatalog);
            });

            Assert.Equal((HttpMethod.Get, RouterEndpoint + "/models"), Assert.Single(requests));
            Assert.Equal(7, OpenRouterModelManager.GetCurrentModelList(RouterEndpoint).Count);
            Assert.Equal(new[] { "high", "low" }, RouterLevels("test/limited"));
            Assert.Equal(new[] { "max", "xhigh", "high", "medium", "low", "minimal", "none" }, RouterLevels("test/all"));
            Assert.Equal(new[] { "max", "xhigh", "high", "medium", "low", "minimal" }, RouterLevels("test/required"));
            Assert.Empty(RouterLevels("test/missing"));
            Assert.Empty(RouterLevels("test/empty"));
            Assert.Empty(RouterLevels("test/malformed"));
            Assert.Empty(RouterLevels("openrouter/auto"));
            Assert.Empty(RouterLevels("test/ALL"));
            Assert.Empty(OpenRouterModelManager.GetReasoningEffortLevels(RouterScope with { EndpointScope = "https://proxy.example" }).ToArray());
            Assert.Empty(OpenRouterModelManager.GetReasoningEffortLevels(RouterScope with { ProviderScope = "OpenAI" }).ToArray());
            Assert.DoesNotContain(OpenRouterModelManager.GetCurrentModelList("https://proxy.example"), model => model.Id == "test/all");
        }
        finally
        {
            OpenRouterModelManager.ResetToDefault();
        }
    }

    /// <summary>Responses from before reset or endpoint replacement cannot republish obsolete metadata.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenRouterDiscovery_DiscardsSupersededResponse(bool reset)
    {
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = OpenRouterModelManager.RefreshAsync("synthetic", RouterEndpoint, (_, _) => gate.Task);
        const string other = "https://proxy.example/v1";
        try
        {
            if (reset)
            {
                OpenRouterModelManager.ResetToDefault();
            }
            else
            {
                await OpenRouterModelManager.RefreshAsync("synthetic", other, (_, _) => Task.FromResult<string?>(RouterCatalog));
            }

            gate.SetResult(RouterCatalog);
            await pending;
            Assert.Empty(RouterLevels("test/all"));
            Assert.Equal(!reset, !OpenRouterModelManager.GetReasoningEffortLevels(RouterScope with { EndpointScope = other }).IsEmpty);
        }
        finally
        {
            OpenRouterModelManager.ResetToDefault();
        }
    }

    /// <summary>Only explicit supported choices send a nested reasoning object in both SDK forms and plain HTTP recovery.</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData("low", true)]
    [InlineData("none", true)]
    [InlineData("max", false)]
    public async Task OpenRouterEffort_UsesNestedObjectAcrossSdkAndRecovery(string? selected, bool live)
    {
        try
        {
            var config = await CreateRouterConfigAsync(selected);
            config.UseLiveOpenRouterModelList = live;
            var handler = new RouterCompletionHandler();
            using var transport = new HttpClient(handler);
            var translator = new OpenRouterTranslator(new NoOpPluginLog(), config, transport);
            var context = new DialogueTranslationContext("Talk", "session", "Guide", []);

            Assert.Equal("Fique.", await translator.TranslateAsync("Stay.", "en", "pt"));
            Assert.Equal("Fique.", await translator.TranslateAsync("Stay.", "en", "pt", context));

            Assert.Equal(new[] { false, true, false }, handler.Requests.Select(body => body.ContainsKey("tools")));
            var expected = live ? selected : null;
            Assert.All(handler.Requests, body =>
            {
                Assert.Equal(expected is not null, body.ContainsKey("reasoning"));
                Assert.Equal(expected, (string?)body.SelectToken("reasoning.effort"));
                Assert.False(body.ContainsKey("reasoning_effort"));
            });
        }
        finally
        {
            OpenRouterModelManager.ResetToDefault();
        }
    }

    /// <summary>A translator created before discovery revalidates its saved choice for every uncached request.</summary>
    [Fact]
    public async Task OpenRouterEffort_RechecksMetadataAfterStartupAndRefreshFailure()
    {
        var config = await CreateRouterConfigAsync("max");
        OpenRouterModelManager.ResetToDefault();
        var handler = new RouterCompletionHandler();
        using var transport = new HttpClient(handler);
        var translator = new OpenRouterTranslator(new NoOpPluginLog(), config, transport);
        try
        {
            await translator.TranslateAsync("First.", "en", "pt");
            await OpenRouterModelManager.RefreshAsync("synthetic", RouterEndpoint, (_, _) => Task.FromResult<string?>(RouterCatalog));
            await translator.TranslateAsync("Second.", "en", "pt");
            await OpenRouterModelManager.RefreshAsync("synthetic", RouterEndpoint, (_, _) => Task.FromResult<string?>(null));
            await translator.TranslateAsync("Third.", "en", "pt");
            Assert.Equal(new string?[] { null, "max", null }, handler.Requests.Select(body => (string?)body.SelectToken("reasoning.effort")));
            Assert.Equal("max", config.GetSavedReasoningEffort(RouterScope));
        }
        finally
        {
            OpenRouterModelManager.ResetToDefault();
        }
    }

    /// <summary>A named effort rejection on either transport must not be retried as a tool rejection.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task OpenRouterEffort_ExplicitRejectionUpdatesOnlySubsequentRequests(int rejectAt)
    {
        try
        {
            await this.WithTemporaryConfigurationDirectoryAsync(async _ =>
            {
                var config = await CreateRouterConfigAsync("high");
                var handler = new RouterCompletionHandler(rejectAt);
                using var transport = new HttpClient(handler);
                var translator = new OpenRouterTranslator(new NoOpPluginLog(), config, transport);
                var context = new DialogueTranslationContext("BattleTalk", "session", "Guide", []);
                var rejected = await translator.TranslateAsync("First.", "en", "pt", context);
                Assert.False(TranslationResultGuard.IsPersistableTranslation(rejected));
                Assert.Equal(rejectAt, handler.Requests.Count);
                Assert.Equal("high", (string?)handler.Requests[^1].SelectToken("reasoning.effort"));
                Assert.Null(config.GetReasoningEffort(RouterScope));
                Assert.Equal("high", config.GetSavedReasoningEffort(RouterScope));
                Assert.Equal("Fique.", await translator.TranslateAsync("Next.", "en", "pt"));
                Assert.False(handler.Requests[^1].ContainsKey("reasoning"));
            });
        }
        finally
        {
            OpenRouterModelManager.ResetToDefault();
        }
    }

    /// <summary>Returns the discovered levels for a particular model on the synthetic route.</summary>
    private static string[] RouterLevels(string model)
    {
        return OpenRouterModelManager.GetReasoningEffortLevels(RouterScope with { ModelId = model }).ToArray();
    }

    /// <summary>Applies one supported selection after populating the simulated live list.</summary>
    private static async Task<Config> CreateRouterConfigAsync(string? selected)
    {
        await OpenRouterModelManager.RefreshAsync("synthetic", RouterEndpoint, (_, _) => Task.FromResult<string?>(RouterCatalog));
        var config = new Config
        {
            OpenRouterBaseUrl = RouterEndpoint, OpenRouterModel = RouterScope.ModelId,
            OpenRouterApiKey = "synthetic", UseLiveOpenRouterModelList = true,
        };
        config.SetReasoningEffort(RouterScope, selected);
        return config;
    }

    /// <summary>Returns plain content to trigger Auto recovery or rejects an explicit reasoning parameter.</summary>
    private sealed class RouterCompletionHandler(int rejectAt = 0) : HttpMessageHandler
    {
        /// <summary>Gets captured SDK and recovery payloads in order.</summary>
        internal List<JObject> Requests { get; } = [];

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.Requests.Add(JObject.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)));
            if (this.Requests.Count == rejectAt)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":{"message":"Unsupported parameter: reasoning.effort with tools."}}"""),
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

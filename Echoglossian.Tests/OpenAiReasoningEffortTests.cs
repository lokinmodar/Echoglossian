// <copyright file="OpenAiReasoningEffortTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using System.Text.Json;
using Echoglossian.Cache;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Echoglossian.Translators.Capabilities;
using Newtonsoft.Json;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Checks reasoning-effort selection, persistence and transmission on the active model.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class OpenAiReasoningEffortTests
{
    private const string SolModel = "gpt-6.2-sol";
    private static readonly LlmCapabilityScope Sol = LlmCapabilityPolicyService.CreateScope(
        Echoglossian.TransEngines.ChatGPT, "OpenAI", "https://api.openai.com/v1", SolModel);

    /// <summary>Discovery preserves the official tool exception without overriding feedback or default-only rules.</summary>
    [Theory]
    [InlineData("LiveRefresh", "https://api.openai.com/v1", false, "none")]
    [InlineData("Observed400", "https://api.openai.com/v1", false, null)]
    [InlineData("LiveRefresh", "https://api.openai.com/v1", true, null)]
    [InlineData("LiveRefresh", "https://custom.example/v1", false, null)]
    public async Task StructuredEffort_DisablesOnlyForTheOfficialToolRule(
        string source, string endpoint, bool defaultOnly, string? expected)
    {
        const string model = "gpt-5.6-terra";
        var config = new Config { ChatGptApiKey = "synthetic", ChatGPTBaseUrl = endpoint, OpenAILlmModel = model };
        var handler = new CaptureCompletion(true);
        using var http = new HttpClient(handler);
        LlmCapabilityCacheManager.Clear();
        try
        {
            LlmCapabilityCacheManager.PublishRule(LlmCapabilityRuleDefinition.ExactModel(
                "ChatGPT", "OpenAI", endpoint, model, LlmCapabilityParameterName.ReasoningEffort,
                LlmCapabilitySupportState.Unsupported, omitWhenDefaultOnly: defaultOnly, source: source));
            var translator = new ChatGPTTranslator(new NoOpPluginLog(), config, new System.ClientModel.Primitives.HttpClientPipelineTransport(http));
            var context = new DialogueTranslationContext("Talk", "session", "Guide", []) { Mode = StructuredDialogueMode.Structured };

            var result = await translator.TranslateAsync("Stay.", "en", "pt", context);

            Assert.Equal("Fique.", result);
            Assert.Equal(1, handler.Count);
            Assert.Equal(expected, handler.Effort);
            Assert.Empty(config.ReasoningEffortByModel);
        }
        finally
        {
            LlmCapabilityCacheManager.Clear();
        }
    }

    /// <summary>Legacy settings omit effort and saved choices survive model changes without leaking across endpoints.</summary>
    [Fact]
    public void ReasoningEffort_RoundTripPreservesOnlyTheSelectedScope()
    {
        var config = JsonConvert.DeserializeObject<Config>("{}")!;
        Assert.Null(config.GetReasoningEffort(Sol));
        Assert.Equal(new[] { "low", "medium", "high", "xhigh" }, LlmCapabilityStaticCatalog.GetReasoningEffortLevels(Sol).ToArray());
        config.SetReasoningEffort(Sol, "high");
        var snapshot = config.CreatePersistenceSnapshot();
        config.SetReasoningEffort(Sol, null);
        var restored = JsonConvert.DeserializeObject<Config>(JsonConvert.SerializeObject(snapshot))!;

        Assert.Null(restored.GetReasoningEffort(Sol with { ModelId = "unknown" }));
        Assert.Null(restored.GetReasoningEffort(Sol with { EndpointScope = "https://custom.example/v1" }));
        Assert.Null(restored.GetReasoningEffort(Sol with { ProviderScope = "OpenAI-Compatible" }));
        restored.SetReasoningEffort(Sol, "none");
        Assert.Equal("high", restored.GetReasoningEffort(Sol));
        Assert.Null(config.GetReasoningEffort(Sol));
        Assert.Equal("high", Assert.Single(snapshot.ReasoningEffortByModel).Value);
    }

    /// <summary>Inspects the effort actually serialized on plain and structured requests.</summary>
    [Theory]
    [InlineData(SolModel, null, false, null)]
    [InlineData(SolModel, null, true, null)]
    [InlineData(SolModel, "low", false, "low")]
    [InlineData(SolModel, "xhigh", true, "xhigh")]
    [InlineData("unknown", "low", true, null)]
    public async Task Translate_UsesEffortOfTheRoutedModel(string model, string? selected, bool dialogue, string? expected)
    {
        var config = new Config
        {
            ChosenTransEngine = (int)(dialogue ? Echoglossian.TransEngines.Google : Echoglossian.TransEngines.ChatGPT),
            UseDialogueLlmOverride = true,
            DialogueLlmEngine = (int)Echoglossian.TransEngines.ChatGPT,
            DialogueLlmEngineKey = nameof(Echoglossian.TransEngines.ChatGPT),
            OpenAILlmModel = model,
            ChatGptApiKey = "synthetic",
        };
        config.SetReasoningEffort(Sol, selected);
        var engine = LlmSurfaceGroupRoutingPolicy.ResolveEngine(config, dialogue ? TranslationSurfaceGroup.Dialogue : TranslationSurfaceGroup.Default);
        Assert.Equal(Echoglossian.TransEngines.ChatGPT, engine);
        var handler = new CaptureCompletion(dialogue);
        using var http = new HttpClient(handler);
        var translator = new ChatGPTTranslator(new NoOpPluginLog(), config, new System.ClientModel.Primitives.HttpClientPipelineTransport(http));

        var result = dialogue
            ? await translator.TranslateAsync("Stay.", "English", "Portuguese", new DialogueTranslationContext("Talk", "1", "Krile", []))
            : await translator.TranslateAsync("Stay.", "English", "Portuguese");

        Assert.Equal("Fique.", result);
        Assert.Equal(expected, handler.Effort);
        Assert.Equal(1, handler.Count);
    }

    /// <summary>Checks that returning both translated fields and projecting just the line share one SDK completion.</summary>
    [Fact]
    public async Task TranslateDialogue_CachedResultRetainsSpeakerAndLine()
    {
        var config = new Config { ChatGptApiKey = "synthetic", OpenAILlmModel = SolModel };
        var handler = new CaptureCompletion(true);
        using var http = new HttpClient(handler);
        var translator = new ChatGPTTranslator(new NoOpPluginLog(), config, new System.ClientModel.Primitives.HttpClientPipelineTransport(http));
        var context = new DialogueTranslationContext("BattleTalk", "battle-1", "The guard", []);

        var line = await translator.TranslateAsync("Stay.", "en", "pt-BR", context);
        var fields = await translator.TranslateDialogueAsync("Stay.", "en", "pt-BR", context);

        Assert.Equal("Fique.", line);
        Assert.Equal(new StructuredDialogueTranslationResponse("Guarda", "Fique."), fields);
        Assert.Equal(1, handler.Count);
    }

    /// <summary>Captures the request to Chat Completions and returns one valid translation.</summary>
    private sealed class CaptureCompletion(bool dialogue) : HttpMessageHandler
    {
        /// <summary>Gets the serialized effort, if present.</summary>
        internal string? Effort { get; private set; }

        /// <summary>Gets the number of dispatches.</summary>
        internal int Count { get; private set; }

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.Count++;
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            this.Effort = json.RootElement.TryGetProperty("reasoning_effort", out var value) ? value.GetString() : null;
            var content = dialogue ? """{"speaker_translated":"Guarda","text_translated":"Fique."}""" : "Fique.";
            var response = new
            {
                id = "chatcmpl-test",
                created = 1,
                model = "test",
                @object = "chat.completion",
                choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content } } },
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonConvert.SerializeObject(response)) };
        }
    }
}

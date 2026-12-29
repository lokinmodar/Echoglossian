// <copyright file="CompatibleChatRecoveryTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using System.Text.Json;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Exercises SDK requests and the HTTP recovery path through the public translation entry point.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class CompatibleChatRecoveryTests
{
    /// <summary>Checks that both projections use one provider request and preserve the speaker from that response.</summary>
    [Theory]
    [InlineData(Echoglossian.TransEngines.DeepSeek)]
    [InlineData(Echoglossian.TransEngines.OpenRouter)]
    [InlineData(Echoglossian.TransEngines.LmStudio)]
    public async Task DialogueResult_ProjectsTextAndSpeakerFromOneCompletion(Echoglossian.TransEngines engine)
    {
        var handler = new ScriptedServer(HttpStatusCode.OK, string.Empty);
        using var transport = new HttpClient(handler) { BaseAddress = new Uri("https://example.invalid/proxy/v1/") };
        var config = new Config
        {
            DeepSeekBaseUrl = transport.BaseAddress.AbsoluteUri,
            DeepSeekModel = "example",
            DeepSeekTranslatorApiKey = "synthetic",
            OpenRouterBaseUrl = transport.BaseAddress.AbsoluteUri,
            OpenRouterModel = "example",
            OpenRouterApiKey = "synthetic",
            LmStudioBaseUrl = transport.BaseAddress.AbsoluteUri,
            LmStudioModel = "example",
        };
        var log = new NoOpPluginLog();
        IDialogueContextAwareTranslator translator = engine switch
        {
            Echoglossian.TransEngines.DeepSeek => new DeepSeekTranslator(log, config, transport),
            Echoglossian.TransEngines.OpenRouter => new OpenRouterTranslator(log, config, transport),
            Echoglossian.TransEngines.LmStudio => new LmStudioTranslator(log, config, transport),
            _ => throw new ArgumentOutOfRangeException(nameof(engine)),
        };
        var context = new DialogueTranslationContext("Talk", "session", "Guide", []);

        Assert.Equal("Bem-vindo.", await translator.TranslateAsync("Welcome.", "en", "pt", context));
        var pair = await translator.TranslateDialogueAsync("Welcome.", "en", "pt", context);

        Assert.Equal(new StructuredDialogueTranslationResponse("Guia", "Bem-vindo."), pair);
        Assert.Equal(new[] { true }, handler.Structured);
        var prompt = Assert.Single(handler.Prompts);
        Assert.Contains("Guide", prompt, StringComparison.Ordinal);
        Assert.Contains("Welcome.", prompt, StringComparison.Ordinal);
    }

    /// <summary>Reuses a known format rejection for this adapter and sends the configured key only when enabled.</summary>
    [Theory]
    [InlineData(false, "synthetic", null)]
    [InlineData(true, "synthetic", "Bearer synthetic")]
    [InlineData(true, " ", null)]
    public async Task RejectedFormat_UsesPlainHttpForThisModel(bool useAuth, string key, string? expectedAuth)
    {
        var handler = new ScriptedServer(HttpStatusCode.BadRequest, "unsupported response_format");
        using var transport = new HttpClient(handler);
        var translator = new LmStudioTranslator(new NoOpPluginLog(), new Config
        {
            LmStudioBaseUrl = "http://localhost:1234/proxy/v1",
            LmStudioModel = "example",
            UseLmStudioAuth = useAuth,
            LmStudioApiKey = key,
        }, transport);
        var context = new DialogueTranslationContext("Talk", "session", "Guide", []);
        var recovered = await translator.TranslateDialogueAsync("Good morning.", "en", "pt", context);
        Assert.Equal(new StructuredDialogueTranslationResponse(string.Empty, "Bom dia."), recovered);
        Assert.Equal("Bom dia.", await translator.TranslateAsync("Morning!", "en", "pt", context));
        Assert.Equal(new[] { true, false, false }, handler.Structured);
        Assert.All(handler.Auth, value => Assert.Equal(expectedAuth, value));
    }

    /// <summary>An explicit structured request probes the model again after Auto learned a format rejection.</summary>
    [Fact]
    public async Task StructuredMode_OverridesAutoRejectionAndRestoresFormatAfterSuccess()
    {
        var handler = new ScriptedServer(HttpStatusCode.BadRequest, "unsupported response_format");
        using var transport = new HttpClient(handler);
        var translator = new LmStudioTranslator(new NoOpPluginLog(), new Config
        {
            LmStudioBaseUrl = "http://localhost:1234/proxy/v1",
            LmStudioModel = "example",
        }, transport);
        var context = new DialogueTranslationContext("Talk", "session", "Guide", []);
        var strict = context with { Mode = StructuredDialogueMode.Structured };
        var translated = new StructuredDialogueTranslationResponse("Guia", "Bem-vindo.");

        Assert.Equal("Bom dia.", await translator.TranslateAsync("Good morning.", "en", "pt", context));
        Assert.Equal(translated, await translator.TranslateDialogueAsync("Good morning.", "en", "pt", strict));
        Assert.Equal(translated, await translator.TranslateDialogueAsync("Welcome.", "en", "pt", context));
        Assert.Equal(new[] { true, false, true, true }, handler.Structured);
    }

    /// <summary>Rejecting an explicit schema is terminal for that request and does not change Auto's next attempt.</summary>
    [Fact]
    public async Task StructuredMode_RejectionNeverDowngradesCurrentOrFollowingAutoRequest()
    {
        var handler = new ScriptedServer(HttpStatusCode.BadRequest, "unsupported response_format");
        using var transport = new HttpClient(handler);
        var translator = new DeepSeekTranslator(new NoOpPluginLog(), new Config
        {
            DeepSeekBaseUrl = "https://example.invalid/proxy/v1",
            DeepSeekTranslatorApiKey = "synthetic",
            DeepSeekModel = "example",
        }, transport);
        var context = new DialogueTranslationContext("BattleTalk", "session", "Guide", []);
        var strict = context with { Mode = StructuredDialogueMode.Structured };

        Assert.Null(await translator.TranslateDialogueAsync("Welcome.", "en", "pt", strict));
        Assert.Equal(new[] { true }, handler.Structured);
        Assert.Equal(new StructuredDialogueTranslationResponse("Guia", "Bem-vindo."),
            await translator.TranslateDialogueAsync("Welcome.", "en", "pt", context));
        Assert.Equal(new[] { true, true }, handler.Structured);
    }

    /// <summary>A terminal provider error does not generate a second translation.</summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task TerminalFailure_DispatchesOnce(HttpStatusCode status)
    {
        var handler = new ScriptedServer(status, "invalid model");
        using var transport = new HttpClient(handler);
        var translator = new LmStudioTranslator(new NoOpPluginLog(), new Config
        {
            LmStudioBaseUrl = "http://localhost:1234/proxy/v1",
            LmStudioModel = "example",
        }, transport);
        var result = await translator.TranslateAsync("Hello.", "en", "pt", new DialogueTranslationContext("Talk", "session", "Guide", []));
        Assert.False(TranslationResultGuard.IsPersistableTranslation(result));
        Assert.Equal(new[] { true }, handler.Structured);
    }

    /// <summary>Distinguishes a missing OpenRouter tool route from a missing model, and probes the next route afresh.</summary>
    [Theory]
    [InlineData("No endpoints found that support tool use.", true)]
    [InlineData("No endpoints found for model example.", false)]
    public async Task OpenRouterNotFound_RecoversOnlyWhenToolRouteIsMissing(string reason, bool missingToolRoute)
    {
        var handler = new ScriptedServer(HttpStatusCode.NotFound, reason);
        using var transport = new HttpClient(handler);
        var translator = new OpenRouterTranslator(new NoOpPluginLog(), new Config
        {
            OpenRouterBaseUrl = "https://example.invalid/proxy/v1",
            OpenRouterModel = "example",
            OpenRouterApiKey = "synthetic",
        }, transport);
        var context = new DialogueTranslationContext("Talk", "session", "Guide", []);

        var first = await translator.TranslateAsync("Good morning.", "en", "pt", context);
        if (!missingToolRoute)
        {
            Assert.False(TranslationResultGuard.IsPersistableTranslation(first));
            Assert.Equal(new[] { true }, handler.Structured);
            return;
        }

        Assert.Equal("Bom dia.", first);
        Assert.Equal("Bem-vindo.", await translator.TranslateAsync("Welcome.", "en", "pt", context));
        Assert.Equal(new[] { true, false, true }, handler.Structured);
    }

    /// <summary>Serves the requested format with an optional first-request failure.</summary>
    private sealed class ScriptedServer(HttpStatusCode status, string failure) : HttpMessageHandler
    {
        internal List<bool> Structured { get; } = [];
        internal List<string?> Auth { get; } = [];

        internal List<string> Prompts { get; } = [];

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/proxy/v1/chat/completions", request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var hasTools = body.RootElement.TryGetProperty("tool_choice", out _);
            var hasFormat = body.RootElement.TryGetProperty("response_format", out _);
            this.Structured.Add(hasTools || hasFormat);
            this.Prompts.Add(body.RootElement.GetProperty("messages")[0].GetProperty("content").ToString());
            this.Auth.Add(request.Headers.Authorization?.ToString());
            if (status != HttpStatusCode.OK && this.Structured.Count == 1)
            {
                return new HttpResponseMessage(status)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { error = new { message = failure } })),
                };
            }

            var content = (hasTools, hasFormat) switch
            {
                (true, _) => """{"id":"example","object":"chat.completion","created":1,"model":"example","choices":[{"index":0,"finish_reason":"tool_calls","message":{"role":"assistant","tool_calls":[{"id":"call_1","type":"function","function":{"name":"submit_dialogue_translation","arguments":"{\"speaker_translated\":\"Guia\",\"text_translated\":\"Bem-vindo.\"}"}}]}}]}""",
                (_, true) => """{"id":"example","object":"chat.completion","created":1,"model":"example","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"{\"speaker_translated\":\"Guia\",\"text_translated\":\"Bem-vindo.\"}"}}]}""",
                _ => """{"choices":[{"message":{"content":"Bom dia."}}]}""",
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };
        }
    }
}

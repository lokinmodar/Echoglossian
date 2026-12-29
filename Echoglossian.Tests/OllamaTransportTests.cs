// <copyright file="OllamaTransportTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using System.Text.Json;
using Echoglossian.PluginUI.EngineConfigUI;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Ollama;
using FluentAssertions;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Verifies routing and limits on inference retries against an Ollama-compatible transport.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class OllamaTransportTests : IDisposable
{
    private static readonly DialogueTranslationContext Dialogue = new("Talk", "npc", "Krile", []);
    private static readonly LlmCapabilityScope Selected = new(
        Echoglossian.TransEngines.Ollama, "Ollama", "http://ollama.example/prefix", "installed:7b");

    /// <inheritdoc />
    public void Dispose()
    {
        LiveModelRefreshCoordinator.ResetForTests();
        OllamaModelManager.ResetToDefault();
    }

    /// <summary>Only the selected model receives a metadata request, even when the server lists several models.</summary>
    [Fact]
    public async Task OllamaEffort_DiscoversOnlyExactNamedLevelsForTheRequestedModelAndServer()
    {
        using var handler = new RecordingHandler(request => request.Method == HttpMethod.Get
            ? Reply(200, """{"models":[{"name":"installed:7b"},{"name":"other:9b"}]}""")
            : Reply(200, """{"thinking":{"values":[true,false,"low","low","medium","unknown","HIGH",7,"max"],"default":"low"}}"""));
        using var transport = new HttpClient(handler);
        await OllamaModelManager.RefreshAsync(Selected.EndpointScope, transport, CancellationToken.None);
        Assert.Equal(new[] { "installed:7b", "other:9b" }, OllamaModelManager.CurrentModelList.Select(model => model.Id));
        Assert.Equal("/prefix/api/tags", Assert.Single(handler.Paths));

        await OllamaModelManager.RefreshSelectedModelAsync(
            Selected.EndpointScope + "/", Selected.ModelId, CancellationToken.None, transport);

        Assert.Equal(new[] { "/prefix/api/tags", "/prefix/api/show" }, handler.Paths);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Post }, handler.Methods);
        using var body = JsonDocument.Parse(handler.Bodies[1]);
        var field = Assert.Single(body.RootElement.EnumerateObject());
        Assert.Equal("model", field.Name);
        Assert.Equal(Selected.ModelId, field.Value.GetString());
        Assert.Equal(new[] { "low", "medium", "max" }, OllamaModelManager.GetReasoningEffortLevels(Selected).ToArray());
        Assert.True(OllamaModelManager.GetReasoningEffortLevels(Selected with { ModelId = "other:9b" }).IsEmpty);
        Assert.True(OllamaModelManager.GetReasoningEffortLevels(Selected with { EndpointScope = "http://second.example" }).IsEmpty);
        Assert.True(OllamaModelManager.GetReasoningEffortLevels(Selected with { ProviderScope = "OpenAI" }).IsEmpty);
    }

    /// <summary>Missing, boolean-only or rejected metadata cannot create controls or discard the valid tag list.</summary>
    [Theory]
    [InlineData(200, """{"thinking":{"values":[true,false]}}""")]
    [InlineData(200, """{"capabilities":["thinking"]}""")]
    [InlineData(200, """{"thinking":{"default":"high"}}""")]
    [InlineData(200, "invalid JSON")]
    [InlineData(404, "not supported")]
    public async Task OllamaEffort_UnsupportedMetadataLeavesTheModelListIntact(int status, string body)
    {
        using var handler = new RecordingHandler(request => request.Method == HttpMethod.Get
            ? Reply(200, """{"models":[{"name":"installed:7b"}]}""")
            : Reply(status, body));
        using var transport = new HttpClient(handler);
        await OllamaModelManager.RefreshAsync(Selected.EndpointScope, transport, CancellationToken.None);
        await OllamaModelManager.RefreshSelectedModelAsync(Selected.EndpointScope, Selected.ModelId, CancellationToken.None, transport);
        Assert.Equal(Selected.ModelId, Assert.Single(OllamaModelManager.CurrentModelList).Id);
        Assert.True(OllamaModelManager.GetReasoningEffortLevels(Selected).IsEmpty);
        Assert.Equal(new[] { "/prefix/api/tags", "/prefix/api/show" }, handler.Paths);
    }

    /// <summary>A suspended lookup is coalesced across redraws and reruns for the latest selection only.</summary>
    [Fact]
    public async Task OllamaEffort_LiveRefreshCoalescesFramesAndObservesShutdown()
    {
        var config = new Config { OllamaUrl = Selected.EndpointScope, OllamaModel = Selected.ModelId };
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new RecordingHandler(async (request, token) =>
        {
            if (first.TrySetResult())
            {
                await release.Task.WaitAsync(token);
                return Reply(200, """{"thinking":{"values":["high"]}}""");
            }

            second.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                cancelled.TrySetResult();
                throw;
            }

            return Reply(500, string.Empty);
        });
        using var transport = new HttpClient(handler);
        OllamaEngineUI.RequestSelectedModelRefresh(config, force: true, transport: transport);
        Assert.Empty(handler.Paths);
        config.UseLiveOllamaModelList = true;
        OllamaEngineUI.RequestSelectedModelRefresh(config, transport: transport);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (var frame = 0; frame < 10; frame++)
        {
            OllamaEngineUI.RequestSelectedModelRefresh(config, transport: transport);
        }

        Assert.Single(handler.Paths);
        config.OllamaModel = "another:9b";
        config.OllamaUrl = "http://ollama.example/other";
        OllamaEngineUI.RequestSelectedModelRefresh(config, transport: transport);
        release.SetResult();
        await second.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { "/prefix/api/show", "/other/api/show" }, handler.Paths);
        using var body = JsonDocument.Parse(handler.Bodies[1]);
        Assert.Equal("another:9b", body.RootElement.GetProperty("model").GetString());
        LiveModelRefreshCoordinator.ResetForPluginShutdown();
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(OllamaModelManager.GetReasoningEffortLevels(Selected).IsEmpty);
    }

    /// <summary>A failed list reload reuses only the same server's snapshot, and resetting rejects a late probe.</summary>
    [Fact]
    public async Task OllamaEffort_PreservesServerListAndRejectsMetadataAfterReset()
    {
        var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lists = 0;
        using var handler = new RecordingHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Task.FromResult(++lists == 1 ? Reply(200, """{"models":[{"name":"installed:7b"}]}""") : Reply(503, "offline"));
            }

            started.TrySetResult();
            return reply.Task;
        });
        using var transport = new HttpClient(handler);
        await OllamaModelManager.RefreshAsync(Selected.EndpointScope, transport, CancellationToken.None);
        await OllamaModelManager.RefreshAsync(Selected.EndpointScope, transport, CancellationToken.None);
        Assert.Equal(Selected.ModelId, Assert.Single(OllamaModelManager.CurrentModelList).Id);
        await OllamaModelManager.RefreshAsync("http://other.example", transport, CancellationToken.None);
        Assert.Same(OllamaTextModelDefaults.PredefinedModels, OllamaModelManager.CurrentModelList);
        var pending = OllamaModelManager.RefreshSelectedModelAsync(Selected.EndpointScope, Selected.ModelId, CancellationToken.None, transport);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        OllamaModelManager.ResetToDefault();
        reply.SetResult(Reply(200, """{"thinking":{"values":["low"]}}"""));
        await pending;
        Assert.True(OllamaModelManager.GetReasoningEffortLevels(Selected).IsEmpty);
    }

    /// <summary>Uses the same eligible choice on both transports without manufacturing a provider default.</summary>
    [Theory]
    [InlineData(true, "low", StructuredDialogueMode.PlainText, "low")]
    [InlineData(true, "high", StructuredDialogueMode.Structured, "high")]
    [InlineData(true, null, StructuredDialogueMode.Structured, null)]
    [InlineData(false, "low", StructuredDialogueMode.PlainText, null)]
    public async Task OllamaEffort_HonorsLivePreferenceOnSdkAndNativeFallback(
        bool live, string? selected, StructuredDialogueMode mode, string? expected)
    {
        var config = new Config { OllamaUrl = Selected.EndpointScope, OllamaModel = Selected.ModelId, UseLiveOllamaModelList = live };
        using var metadata = new HttpClient(new RecordingHandler(_ => Reply(200, """{"thinking":{"values":["low","high"]}}""")));
        await OllamaModelManager.RefreshSelectedModelAsync(Selected.EndpointScope, Selected.ModelId, CancellationToken.None, metadata);
        config.SetReasoningEffort(Selected, selected);
        using var handler = new RecordingHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal)
            ? Reply(404, "404 page not found")
            : Reply(200, mode == StructuredDialogueMode.Structured
                ? """{"response":"{\"speaker_translated\":\"\",\"text_translated\":\"Fique.\"}"}"""
                : """{"response":"Fique."}"""));
        using var transport = new HttpClient(handler);
        var translator = new OllamaTranslator(new NoOpPluginLog(), config, transport);
        config.SetReasoningEffort(Selected, null);
        var result = await translator.TranslateAsync("Stay.", "en", "pt", Dialogue with { Mode = mode });
        Assert.Equal("Fique.", result);
        Assert.Equal(new[] { "/prefix/v1/chat/completions", "/prefix/api/generate" }, handler.Paths);
        using var sdk = JsonDocument.Parse(handler.Bodies[0]);
        using var native = JsonDocument.Parse(handler.Bodies[1]);
        Assert.False(sdk.RootElement.TryGetProperty("think", out _));
        Assert.False(native.RootElement.TryGetProperty("reasoning_effort", out _));
        Assert.Equal(expected != null, sdk.RootElement.TryGetProperty("reasoning_effort", out var sdkEffort));
        Assert.Equal(expected != null, native.RootElement.TryGetProperty("think", out var nativeEffort));
        if (expected != null)
        {
            Assert.Equal(expected, sdkEffort.GetString());
            Assert.Equal(expected, nativeEffort.GetString());
        }
    }

    /// <summary>The first default translation cannot hide the saved preference once discovery finishes.</summary>
    [Fact]
    public async Task OllamaEffort_RestoresPreferenceAfterDiscoveryWithoutBlockingOrSharingTheDefaultResult()
    {
        using var metadata = new HttpClient(new RecordingHandler(_ => Reply(200, """{"thinking":{"values":["low"]}}""")));
        var config = new Config { OllamaUrl = Selected.EndpointScope, OllamaModel = Selected.ModelId, UseLiveOllamaModelList = true };
        await OllamaModelManager.RefreshSelectedModelAsync(Selected.EndpointScope, Selected.ModelId, CancellationToken.None, metadata);
        config.SetReasoningEffort(Selected, "low");
        OllamaModelManager.ResetToDefault();
        using var handler = new RecordingHandler(_ => Reply(200,
            """{"id":"test","model":"test","created":1,"object":"chat.completion","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"Fique."}}]}"""));
        using var transport = new HttpClient(handler);
        var translator = new OllamaTranslator(new NoOpPluginLog(), config, transport);
        Assert.Equal("Fique.", await translator.TranslateAsync("Stay.", "en", "pt"));
        await OllamaModelManager.RefreshSelectedModelAsync(Selected.EndpointScope, Selected.ModelId, CancellationToken.None, metadata);
        Assert.Equal("Fique.", await translator.TranslateAsync("Stay.", "en", "pt"));
        Assert.Equal("Fique.", await translator.TranslateAsync("Stay.", "en", "pt"));
        Assert.Equal(2, handler.Bodies.Count);
        using var before = JsonDocument.Parse(handler.Bodies[0]);
        using var after = JsonDocument.Parse(handler.Bodies[1]);
        Assert.False(before.RootElement.TryGetProperty("reasoning_effort", out _));
        Assert.Equal("low", after.RootElement.GetProperty("reasoning_effort").GetString());
    }

    /// <summary>A native-only server incurs one negotiation and keeps its configured URL prefix.</summary>
    [Fact]
    public async Task MissingChatRoute_RemembersNativeRouteForFollowingLines()
    {
        using var handler = new RecordingHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal)
                ? Reply(404, "404 page not found")
                : Reply(200, """{"response":"Olá."}"""));
        using var transport = new HttpClient(handler);
        var translator = new OllamaTranslator(new NoOpPluginLog(), new Config { OllamaUrl = "http://ollama.example/prefix/" }, transport);

        (await translator.TranslateAsync("Hello.", "English", "Portuguese")).Should().Be("Olá.");
        (await translator.TranslateAsync("Welcome.", "English", "Portuguese")).Should().Be("Olá.");

        handler.Paths.Should().Equal("/prefix/v1/chat/completions", "/prefix/api/generate", "/prefix/api/generate");
        using var request = JsonDocument.Parse(handler.Bodies[1]);
        request.RootElement.GetProperty("prompt").GetString().Should().Contain("Hello.");
        request.RootElement.GetProperty("stream").GetBoolean().Should().BeFalse();
    }

    /// <summary>Switching to the native endpoint must preserve the selected dialogue format.</summary>
    [Theory]
    [InlineData(StructuredDialogueMode.PlainText, false)]
    [InlineData(StructuredDialogueMode.Structured, true)]
    public async Task MissingChatRoute_NativeRequestPreservesDialogueMode(StructuredDialogueMode mode, bool requireSchema)
    {
        using var handler = new RecordingHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal)
                ? Reply(404, "404 page not found")
                : Reply(200, requireSchema
                    ? """{"response":"{\"speaker_translated\":\"Guia\",\"text_translated\":\"Bem-vindo.\"}"}"""
                    : """{"response":"Bem-vindo."}"""));
        using var transport = new HttpClient(handler);
        var translator = new OllamaTranslator(new NoOpPluginLog(), new Config(), transport);
        var context = Dialogue with { SpeakerName = "Guide", Mode = mode };

        var result = await translator.TranslateDialogueAsync("Welcome.", "en", "pt", context);

        Assert.Equal(new StructuredDialogueTranslationResponse(requireSchema ? "Guia" : string.Empty, "Bem-vindo."), result);
        handler.Paths.Should().Equal("/v1/chat/completions", "/api/generate");
        using var sdk = JsonDocument.Parse(handler.Bodies[0]);
        using var native = JsonDocument.Parse(handler.Bodies[1]);
        Assert.Equal(requireSchema, sdk.RootElement.TryGetProperty("response_format", out _));
        Assert.Equal(requireSchema, native.RootElement.TryGetProperty("format", out _));
        Assert.Equal(sdk.RootElement.GetProperty("messages")[0].GetProperty("content").GetString(),
            native.RootElement.GetProperty("prompt").GetString());
    }

    /// <summary>A rejected response schema is retried once against the native schema endpoint.</summary>
    [Fact]
    public async Task UnsupportedResponseFormat_UsesNativeSchemaAndBoundsRecovery()
    {
        using var handler = new RecordingHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal)
                ? Reply(400, """{"error":{"message":"response_format is not supported"}}""")
                : Reply(200, """{"response":"invalid structured output"}"""));
        using var transport = new HttpClient(handler);
        var translator = new OllamaTranslator(new NoOpPluginLog(), new Config(), transport);

        var translated = await translator.TranslateAsync("Hello.", "English", "Portuguese", Dialogue);

        translated.Should().Contain("Invalid structured Ollama response");
        handler.Paths.Should().Equal("/v1/chat/completions", "/api/generate");
        using var native = JsonDocument.Parse(handler.Bodies[1]);
        native.RootElement.GetProperty("format").GetProperty("properties").GetProperty("text_translated")
            .GetProperty("type").GetString().Should().Be("string");
        native.RootElement.GetProperty("prompt").GetString().Should().Contain("Krile");
    }

    /// <summary>Ambiguous or terminal failures never launch another inference request.</summary>
    [Theory]
    [InlineData(401)]
    [InlineData(404)]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task ProviderFailure_ReturnsErrorAfterOneRequest(int status)
    {
        using var handler = new RecordingHandler(_ => Reply(status, """{"error":{"message":"model unavailable"}}"""));
        using var transport = new HttpClient(handler);
        var translator = new OllamaTranslator(new NoOpPluginLog(), new Config(), transport);

        var result = await translator.TranslateAsync("Hello.", "English", "Portuguese", Dialogue);

        result.Should().Contain("Ollama error");
        handler.Paths.Should().Equal("/v1/chat/completions");
    }

    /// <summary>A lost response does not reissue the same inference through the native endpoint.</summary>
    [Fact]
    public async Task TransportTimeout_DoesNotResendDialogue()
    {
        using var handler = new RecordingHandler(_ => throw new TaskCanceledException("The request timed out."));
        using var transport = new HttpClient(handler);
        var translator = new OllamaTranslator(new NoOpPluginLog(), new Config(), transport);

        var result = await translator.TranslateAsync("Hello.", "English", "Portuguese", Dialogue);

        result.Should().Contain("Ollama error");
        handler.Paths.Should().Equal("/v1/chat/completions");
    }

    /// <summary>Builds a simulated provider response.</summary>
    internal static HttpResponseMessage Reply(int status, string body)
    {
        return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
    }

    /// <summary>Captures the requests emitted by both implementations before responding.</summary>
    internal sealed class RecordingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        /// <summary>Wraps an immediate reply for requests that do not need an asynchronous gate.</summary>
        internal RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> reply)
            : this((request, _) => Task.FromResult(reply(request)))
        {
        }

        public List<string> Paths { get; } = [];

        /// <summary>Gets the verbs used for each recorded endpoint.</summary>
        public List<HttpMethod> Methods { get; } = [];

        public List<string> Bodies { get; } = [];

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.Paths.Add(request.RequestUri!.AbsolutePath);
            this.Methods.Add(request.Method);
            this.Bodies.Add(request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            return await respond(request, cancellationToken);
        }
    }
}

// <copyright file="OllamaTransportTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using System.Text.Json;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using FluentAssertions;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Verifies routing and limits on inference retries against an Ollama-compatible transport.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class OllamaTransportTests
{
    private static readonly DialogueTranslationContext Dialogue = new("Talk", "npc", "Krile", []);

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
    private static HttpResponseMessage Reply(int status, string body)
    {
        return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
    }

    /// <summary>Captures the requests emitted by both implementations before responding.</summary>
    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        public List<string> Bodies { get; } = [];

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.Paths.Add(request.RequestUri!.AbsolutePath);
            this.Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return respond(request);
        }
    }
}

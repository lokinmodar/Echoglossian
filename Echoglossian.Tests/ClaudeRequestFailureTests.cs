// <copyright file="ClaudeRequestFailureTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using FluentAssertions;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Verifies which Claude failures may trigger one plain translation.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class ClaudeRequestFailureTests
{
    /// <summary>Only a rejected tool capability can trigger a new request after an HTTP failure.</summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "This model does not support tool_choice.", 2)]
    [InlineData(HttpStatusCode.BadRequest, "Invalid model.", 1)]
    [InlineData(HttpStatusCode.Unauthorized, "Invalid API key.", 1)]
    [InlineData(HttpStatusCode.TooManyRequests, "Too many requests.", 1)]
    [InlineData(HttpStatusCode.InternalServerError, "Unexpected server error.", 1)]
    public async Task TranslateDialogue_ProviderError_BoundsRequestCount(HttpStatusCode status, string reason, int expectedRequests)
    {
        var handler = new RejectFirstRequestHandler(status, reason);
        using var http = new HttpClient(handler);
        var translator = new ClaudeTranslator(
            new NoOpPluginLog(),
            new Config { ClaudeApiKey = "synthetic", ClaudeBaseUrl = "https://claude.example", ClaudeModel = "test-model" },
            http);

        var result = await translator.TranslateAsync("Stay.", "English", "Portuguese", new DialogueTranslationContext("Talk", "1", "Krile", []));

        handler.Count.Should().Be(expectedRequests);
        if (expectedRequests == 2)
        {
            result.Should().Be("Fique.");
        }
        else
        {
            result.Should().StartWith("[");
        }
    }

    /// <summary>Returns a provider error once, then a valid plain translation.</summary>
    private sealed class RejectFirstRequestHandler(HttpStatusCode status, string reason) : HttpMessageHandler
    {
        /// <summary>Gets the number of SDK dispatches.</summary>
        internal int Count { get; private set; }

        /// <inheritdoc/>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.Count++;
            var body = this.Count == 1
                ? System.Text.Json.JsonSerializer.Serialize(new { type = "error", error = new { type = "invalid_request_error", message = reason } })
                : """{"type":"message","role":"assistant","id":"msg_test","model":"test-model","usage":{"input_tokens":6,"output_tokens":2},"stop_reason":"end_turn","stop_sequence":null,"content":[{"type":"text","text":"Fique."}]}""";
            return Task.FromResult(new HttpResponseMessage(this.Count == 1 ? status : HttpStatusCode.OK)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }
}

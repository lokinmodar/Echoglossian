// <copyright file="GeminiDialogueTransportTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using System.Text.Json;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using FluentAssertions;
using Google.GenAI.Types;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Exercises recovery through the Gemini SDK's HTTP transport.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public class GeminiDialogueTransportTests
{
    /// <summary>Retries in text mode only when the provider explicitly rejects the response format.</summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "Unsupported responseJsonSchema", true)]
    [InlineData(HttpStatusCode.BadRequest, "Invalid API key", false)]
    [InlineData(HttpStatusCode.Unauthorized, "Authentication failed", false)]
    [InlineData(HttpStatusCode.TooManyRequests, "Quota exhausted", false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "Service unavailable", false)]
    [InlineData(HttpStatusCode.RequestTimeout, "Timeout", false)]
    public async Task DialogueFailure_OnlyResendsForSchemaRejection(HttpStatusCode status, string message, bool expectFallback)
    {
        using var handler = new SchemaFailureHandler(status, message);
        using var http = new HttpClient(handler);
        var translator = new GeminiTranslator(
            new NoOpPluginLog(),
            new Config { GeminiTranslatorApiKey = "synthetic", GeminiModelId = "test-model" },
            new ClientOptions { HttpClientFactory = () => http });
        var context = new DialogueTranslationContext("Talk", "session", "NPC", []);

        var result = await translator.TranslateAsync("Stay close.", "English", "Portuguese", context);

        handler.Requests.Should().HaveCount(expectFallback ? 2 : 1);
        handler.LastRequestPath.Should().EndWith("/models/test-model:generateContent");
        handler.Requests[0].Should().Contain("responseJsonSchema");
        if (expectFallback)
        {
            handler.Requests[1].Should().Contain("Stay close.").And.Contain("NPC").And.NotContain("responseJsonSchema");
            result.Should().Be("Fique perto.");
        }
        else
        {
            result.Should().NotBeNullOrEmpty();
            TranslationResultGuard.IsPersistableTranslation(result).Should().BeFalse();
        }
    }

    /// <summary>Returns a provider error followed by a valid plain-text candidate.</summary>
    private sealed class SchemaFailureHandler(HttpStatusCode status, string message) : HttpMessageHandler
    {
        /// <summary>Gets the JSON bodies emitted by the real client.</summary>
        public List<string> Requests { get; } = [];

        /// <summary>Gets the SDK request path without any authentication parameters.</summary>
        public string? LastRequestPath { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.LastRequestPath = request.RequestUri?.AbsolutePath;
            this.Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            if (this.Requests.Count == 1)
            {
                return new HttpResponseMessage(status)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { error = new { code = (int)status, message } })),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"candidates":[{"content":{"parts":[{"text":"Fique perto."}]}}]}"""),
            };
        }
    }
}

// <copyright file="ChatGptDialogueRecoveryTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.ClientModel.Primitives;
using System.Net;
using System.Text.Json;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using FluentAssertions;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Checks the SDK and translator together for duplicate inference after a provider error.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class ChatGptDialogueRecoveryTests
{
    /// <summary>Only an explicit rejection of the structured format allows a plain fallback.</summary>
    [Theory]
    [InlineData(400, "Function tools conflict with the default reasoning_effort.", true)]
    [InlineData(422, "Unsupported response_format.", true)]
    [InlineData(400, "Invalid model.", false)]
    [InlineData(401, "Authentication failed.", false)]
    [InlineData(403, "Permission denied.", false)]
    [InlineData(429, "Quota exhausted.", false)]
    [InlineData(500, "Internal server error.", false)]
    [InlineData(0, "Transport timeout after dispatch.", false)]
    public async Task StructuredFailure_OnlyResendsForRejectedFormat(int status, string reason, bool expectFallback)
    {
        using var handler = new FailOnceHandler(status, reason);
        using var http = new HttpClient(handler);
        var translator = new ChatGPTTranslator(
            new NoOpPluginLog(),
            new Config { ChatGptApiKey = "synthetic", OpenAILlmModel = "test-model", ChatGPTBaseUrl = "https://example.invalid/v1" },
            new HttpClientPipelineTransport(http));
        var context = new DialogueTranslationContext("Talk", "1", "Krile", []);

        var result = await translator.TranslateAsync("Stay.", "English", "Portuguese", context);

        handler.Bodies.Should().HaveCount(expectFallback ? 2 : 1);
        handler.Bodies[0].Should().Contain("\"tool_choice\"");
        if (expectFallback)
        {
            handler.Bodies[1].Should().Contain("Krile").And.NotContain("\"tools\"");
            result.Should().Be("Fique.");
        }
        else
        {
            result.Should().NotBeNullOrEmpty();
            TranslationResultGuard.IsPersistableTranslation(result).Should().BeFalse();
        }
    }

    /// <summary>Returns the first failure and records whether the SDK or translator sends a second request.</summary>
    private sealed class FailOnceHandler(int status, string reason) : HttpMessageHandler
    {
        /// <summary>Gets the serialized requests in send order.</summary>
        public List<string> Bodies { get; } = [];

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            if (this.Bodies.Count == 1)
            {
                if (status == 0)
                {
                    throw new TaskCanceledException(reason);
                }

                return new HttpResponseMessage((HttpStatusCode)status)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { error = new { message = reason } })),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"id":"chatcmpl-test","created":1,"model":"test-model","object":"chat.completion","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"Fique."}}]}"""),
            };
        }
    }
}

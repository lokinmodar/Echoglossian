// <copyright file="DialogueSdkCancellationTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Exercises cancellation through the three native SDKs with a blocked HTTP transport.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class DialogueSdkCancellationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly DialogueTranslationContext Dialogue = new("Talk", "1", "Guard", []) { Glossary = [] };

    /// <summary>Canceling the last waiter stops the structured request, direct text or Auto fallback in progress.</summary>
    [Theory]
    [InlineData(Echoglossian.TransEngines.ChatGPT, StructuredDialogueMode.Auto, 1)]
    [InlineData(Echoglossian.TransEngines.ChatGPT, StructuredDialogueMode.Auto, 2)]
    [InlineData(Echoglossian.TransEngines.ChatGPT, StructuredDialogueMode.PlainText, 1)]
    [InlineData(Echoglossian.TransEngines.Claude, StructuredDialogueMode.Auto, 1)]
    [InlineData(Echoglossian.TransEngines.Claude, StructuredDialogueMode.Auto, 2)]
    [InlineData(Echoglossian.TransEngines.Claude, StructuredDialogueMode.PlainText, 1)]
    [InlineData(Echoglossian.TransEngines.Gemini, StructuredDialogueMode.Auto, 1)]
    [InlineData(Echoglossian.TransEngines.Gemini, StructuredDialogueMode.Auto, 2)]
    [InlineData(Echoglossian.TransEngines.Gemini, StructuredDialogueMode.PlainText, 1)]
    public async Task TranslateDialogueAsync_LastWaiterCancels_StopsTransportWithoutRetry(
        Echoglossian.TransEngines engine, StructuredDialogueMode mode, int blockAt)
    {
        using var handler = new BlockingHandler(engine, blockAt);
        using var http = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        var log = new CapturingPluginLog();
        var translator = CreateTranslator(engine, log, http);
        var context = Dialogue with { Mode = mode };

        var request = translator.TranslateDialogueAsync("Stay.", "en", "pt", context, cancellation.Token);
        await handler.Started.Task.WaitAsync(Timeout);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(Timeout));
        await handler.Stopped.Task.WaitAsync(Timeout);
        Assert.Equal(blockAt, handler.Requests.Count);
        Assert.Equal(mode == StructuredDialogueMode.Auto, handler.Requests[0]);
        Assert.Equal(blockAt == 1 && mode == StructuredDialogueMode.Auto, handler.Requests[^1]);
        Assert.Empty(log.ErrorMessages);

        // A later caller must be able to retry the same key. The synthetic reply only supports text.
        var retry = await translator.TranslateDialogueAsync("Stay.", "en", "pt", context).WaitAsync(Timeout);
        Assert.Equal("\"Fique.\"", retry?.TextTranslated);
        Assert.Equal(blockAt + (mode == StructuredDialogueMode.Auto ? 2 : 1), handler.Requests.Count);
    }

    /// <summary>One canceled caller leaves its peer's transport running and only the successful result is cached.</summary>
    [Theory]
    [InlineData(Echoglossian.TransEngines.ChatGPT)]
    [InlineData(Echoglossian.TransEngines.Claude)]
    [InlineData(Echoglossian.TransEngines.Gemini)]
    public async Task TranslateDialogueAsync_OneWaiterCancels_PreservesPeerAndQuotedLine(Echoglossian.TransEngines engine)
    {
        using var handler = new BlockingHandler(engine, 1);
        using var http = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        var translator = CreateTranslator(engine, new CapturingPluginLog(), http);
        var context = Dialogue with { Mode = StructuredDialogueMode.PlainText };

        var first = translator.TranslateDialogueAsync("Stay.", "en", "pt", context, cancellation.Token);
        await handler.Started.Task.WaitAsync(Timeout);
        var peer = translator.TranslateDialogueAsync("Stay.", "en", "pt", context);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Timeout));
        handler.Release.SetResult();

        var translated = await peer.WaitAsync(Timeout);
        Assert.Equal("\"Fique.\"", translated?.TextTranslated);
        Assert.Equal(translated, await translator.TranslateDialogueAsync("Stay.", "en", "pt", context));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => translator.TranslateDialogueAsync("Stay.", "en", "pt", context, cancellation.Token));
        Assert.False(handler.Stopped.Task.IsCompleted);
        Assert.False(Assert.Single(handler.Requests));

        var plain = await ((ITranslator)translator).TranslateAsync("Stay.", "en", "pt");
        Assert.Equal("Fique.", plain);
        Assert.Equal(2, handler.Requests.Count);
    }

    /// <summary>Injects the same controlled HTTP transport into the selected SDK.</summary>
    private static IDialogueContextAwareTranslator CreateTranslator(
        Echoglossian.TransEngines engine, CapturingPluginLog log, HttpClient http)
    {
        var config = new Config
        {
            ChatGptApiKey = "synthetic",
            OpenAILlmModel = "gpt-6.2-sol",
            ClaudeApiKey = "synthetic",
            GeminiTranslatorApiKey = new string('k', 25),
        };
        return engine switch
        {
            Echoglossian.TransEngines.ChatGPT => new ChatGPTTranslator(log, config, new HttpClientPipelineTransport(http)),
            Echoglossian.TransEngines.Claude => new ClaudeTranslator(log, config, http),
            Echoglossian.TransEngines.Gemini => new GeminiTranslator(log, config, new Google.GenAI.Types.ClientOptions { HttpClientFactory = () => http }),
            _ => throw new ArgumentOutOfRangeException(nameof(engine)),
        };
    }

    /// <summary>Blocks a chosen request and returns a quoted line in the provider's native response envelope.</summary>
    private sealed class BlockingHandler(Echoglossian.TransEngines engine, int blockAt) : HttpMessageHandler
    {
        /// <summary>Gets the formats sent by the SDK, true for structured requests.</summary>
        internal List<bool> Requests { get; } = [];

        /// <summary>Gets the signal that the selected request has reached the HTTP boundary.</summary>
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets the signal that the transport observed cancellation.</summary>
        internal TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets the signal to complete the blocked request successfully.</summary>
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JObject.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            this.Requests.Add(body["response_format"] != null || body["tool_choice"] != null ||
                body.SelectToken("generationConfig.responseJsonSchema") != null);
            if (this.Requests.Count == blockAt)
            {
                this.Started.SetResult();
                try
                {
                    await this.Release.Task.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    this.Stopped.SetResult();
                    throw;
                }
            }

            var payload = engine switch
            {
                Echoglossian.TransEngines.ChatGPT => """{"id":"chatcmpl-test","created":1,"model":"test","object":"chat.completion","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"\"Fique.\""}}]}""",
                Echoglossian.TransEngines.Claude => """{"id":"msg_test","type":"message","role":"assistant","model":"test","usage":{"input_tokens":4,"output_tokens":2},"stop_reason":"end_turn","stop_sequence":null,"content":[{"type":"text","text":"\"Fique.\""}]}""",
                Echoglossian.TransEngines.Gemini => """{"candidates":[{"content":{"parts":[{"text":"\"Fique.\""}]}}]}""",
                _ => throw new ArgumentOutOfRangeException(nameof(engine)),
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        }
    }
}

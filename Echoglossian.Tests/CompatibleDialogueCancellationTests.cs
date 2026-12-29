// <copyright file="CompatibleDialogueCancellationTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Collections.Concurrent;
using System.Net;
using System.Text;

using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Exercises shared cancellation on compatible Chat Completions and native Ollama recovery.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class CompatibleDialogueCancellationTests
{
    private const string ChatPath = "/v1/chat/completions";
    private const string NativePath = "/api/generate";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly DialogueTranslationContext Dialogue = new("Talk", "1", "Guard", [])
    {
        TranslateSpeaker = true,
        Glossary = [],
    };

    private static readonly StructuredDialogueTranslationResponse Translation = new("Guarda", "Fique.");

    /// <summary>Gets the expected SDK format and whether Ollama must first fall back to its native endpoint.</summary>
    public static TheoryData<Echoglossian.TransEngines, string, bool> Routes { get; } = new()
    {
        { Echoglossian.TransEngines.DeepSeek, "json_object", false },
        { Echoglossian.TransEngines.LmStudio, "json_schema", false },
        { Echoglossian.TransEngines.OpenRouter, "tool", false },
        { Echoglossian.TransEngines.Ollama, "json_schema", false },
        { Echoglossian.TransEngines.Ollama, "json_schema", true },
    };

    /// <summary>The last consumer stops the actual HTTP request and a fresh call can reuse the same key.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task LastConsumerCancels_StopsTransportWithoutRetryAndReleasesKey(
        Echoglossian.TransEngines engine, string format, bool native)
    {
        using var handler = new BlockingTransport(native);
        using var http = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        var log = new CapturingPluginLog();
        var translator = CreateTranslator(engine, log, http);

        var pending = translator.TranslateDialogueAsync("Stay.", "en", "pt", Dialogue, cancellation.Token);
        await handler.Started.Task.WaitAsync(Timeout);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Timeout));
        await handler.Stopped.Task.WaitAsync(Timeout);
        AssertRequests(handler, format, native, retried: false);
        var retried = await translator.TranslateDialogueAsync("Stay.", "en", "pt", Dialogue).WaitAsync(Timeout);
        Assert.Equal(Translation, retried);
        Assert.Equal(retried, await translator.TranslateDialogueAsync("Stay.", "en", "pt", Dialogue).WaitAsync(Timeout));
        AssertRequests(handler, format, native, retried: true);
        AssertNoCancellationFailure(log);
    }

    /// <summary>One canceled consumer leaves the shared request alive for its peer and the next cache hit.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task OneConsumerCancels_PeerReceivesAndCachesTheSameStructuredReply(
        Echoglossian.TransEngines engine, string format, bool native)
    {
        using var handler = new BlockingTransport(native);
        using var http = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        var log = new CapturingPluginLog();
        var translator = CreateTranslator(engine, log, http);

        var first = translator.TranslateDialogueAsync("Stay.", "en", "pt", Dialogue, cancellation.Token);
        await handler.Started.Task.WaitAsync(Timeout);
        var peer = translator.TranslateDialogueAsync("Stay.", "en", "pt", Dialogue);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Timeout));
        Assert.False(peer.IsCompleted);
        handler.Release.SetResult();

        Assert.Equal(Translation, await peer.WaitAsync(Timeout));
        Assert.Equal(Translation, await translator.TranslateDialogueAsync("Stay.", "en", "pt", Dialogue).WaitAsync(Timeout));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => translator.TranslateDialogueAsync("Stay.", "en", "pt", Dialogue, cancellation.Token));
        Assert.False(handler.Stopped.Task.IsCompleted);
        AssertRequests(handler, format, native, retried: false);
        AssertNoCancellationFailure(log);
    }

    /// <summary>Verifies no text fallback occurred, including after a learned Ollama endpoint rejection.</summary>
    private static void AssertRequests(BlockingTransport handler, string format, bool native, bool retried)
    {
        var expected = new List<(string Path, string Format)> { (ChatPath, format) };
        if (native)
        {
            expected.Add((NativePath, "native-schema"));
        }

        if (retried)
        {
            expected.Add(expected[^1]);
        }

        Assert.Equal(expected, handler.Requests.ToArray());
    }

    /// <summary>Discarded dialogue must not be reported as a failed translation or a format rejection.</summary>
    private static void AssertNoCancellationFailure(CapturingPluginLog log)
    {
        Assert.Empty(log.ErrorMessages);
        Assert.Empty(log.WarningMessages);
        Assert.DoesNotContain(log.DebugMessages, line => line.Contains("structured-failure", StringComparison.Ordinal) ||
            line.Contains("structured-fallback", StringComparison.Ordinal));
    }

    /// <summary>Uses only the injected transport, including during native Ollama recovery.</summary>
    private static IDialogueContextAwareTranslator CreateTranslator(
        Echoglossian.TransEngines engine, CapturingPluginLog log, HttpClient http)
    {
        const string endpoint = "https://example.invalid/v1";
        var config = new Config
        {
            DeepSeekBaseUrl = endpoint,
            DeepSeekModel = "test-model",
            DeepSeekTranslatorApiKey = "synthetic",
            LmStudioBaseUrl = endpoint,
            LmStudioModel = "test-model",
            OpenRouterBaseUrl = endpoint,
            OpenRouterModel = "test-model",
            OpenRouterApiKey = "synthetic",
            OllamaUrl = "https://example.invalid",
            OllamaModel = "test-model",
        };
        return engine switch
        {
            Echoglossian.TransEngines.DeepSeek => new DeepSeekTranslator(log, config, http),
            Echoglossian.TransEngines.LmStudio => new LmStudioTranslator(log, config, http),
            Echoglossian.TransEngines.OpenRouter => new OpenRouterTranslator(log, config, http),
            Echoglossian.TransEngines.Ollama => new OllamaTranslator(log, config, http),
            _ => throw new ArgumentOutOfRangeException(nameof(engine)),
        };
    }

    /// <summary>Holds one transport request until the provider token is canceled or a peer releases it.</summary>
    private sealed class BlockingTransport(bool native) : HttpMessageHandler
    {
        private int dispatchCount;

        /// <summary>Gets the received paths and response formats, including any unexpected retries.</summary>
        internal ConcurrentQueue<(string Path, string Format)> Requests { get; } = new();

        /// <summary>Gets a signal for the first blocked network request.</summary>
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets a signal that the provider token canceled the blocked request.</summary>
        internal TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets the gate for allowing the shared request to succeed.</summary>
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JObject.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var format = body["tool_choice"] != null ? "tool" :
                body["format"] != null ? "native-schema" : (string?)body.SelectToken("response_format.type") ?? "text";
            this.Requests.Enqueue((request.RequestUri!.AbsolutePath, format));
            var index = Interlocked.Increment(ref this.dispatchCount);
            if (native && index == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed)
                {
                    Content = new StringContent("""{"error":{"message":"Method not allowed."}}""", Encoding.UTF8, "application/json"),
                };
            }

            if (index == (native ? 2 : 1))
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

            var payload = format switch
            {
                "native-schema" => """{"response":"{\"speaker_translated\":\"Guarda\",\"text_translated\":\"Fique.\"}"}""",
                "tool" => """{"id":"test","created":1,"model":"test-model","object":"chat.completion","choices":[{"index":0,"finish_reason":"tool_calls","message":{"role":"assistant","tool_calls":[{"id":"call","type":"function","function":{"name":"submit_dialogue_translation","arguments":"{\"speaker_translated\":\"Guarda\",\"text_translated\":\"Fique.\"}"}}]}}]}""",
                _ => """{"id":"test","created":1,"model":"test-model","object":"chat.completion","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"{\"speaker_translated\":\"Guarda\",\"text_translated\":\"Fique.\"}"}}]}""",
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        }
    }
}

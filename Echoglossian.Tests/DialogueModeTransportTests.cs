// <copyright file="DialogueModeTransportTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;

using Echoglossian.PluginUI.Helpers;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>Checks dialogue format selection against the actual SDK request bodies.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class DialogueModeTransportTests
{
    /// <summary>Changing the client language on one adapter updates custom prompts on direct, structured and fallback calls.</summary>
    [Theory]
    [InlineData(Echoglossian.TransEngines.ChatGPT)]
    [InlineData(Echoglossian.TransEngines.OpenRouter)]
    [InlineData(Echoglossian.TransEngines.DeepSeek)]
    [InlineData(Echoglossian.TransEngines.LmStudio)]
    [InlineData(Echoglossian.TransEngines.Ollama)]
    [InlineData(Echoglossian.TransEngines.Gemini)]
    [InlineData(Echoglossian.TransEngines.Claude)]
    public async Task CustomPrompt_ClientLanguageChanges_PreservesLiteralDataOnEveryRoute(Echoglossian.TransEngines engine)
    {
        const string line = "Keep {sourceLanguage}, {targetLanguage} and {text}.";
        const string template = "Custom {SourceLanguage}/{TARGETLANGUAGE} [{Text}]";
        using var handler = new DialogueServer(engine);
        using var transport = new HttpClient(handler);
        var translator = CreateTranslator(engine, new CapturingPluginLog(), transport, template);
        var context = new DialogueTranslationContext("Talk", "session", "Guide", []);
        foreach (var source in new[] { "en", "de", "fr", "ja" })
        {
            var start = handler.Prompts.Count;
            var expected = $"Custom {source}/pt-BR [{line}]";
            Assert.Equal("Fique perto.", await ((ITranslator)translator).TranslateAsync(line, source, "pt-BR"));
            Assert.Equal("Fique perto.", await translator.TranslateAsync(line, source, "pt-BR", context));

            Assert.Equal(start + 3, handler.Prompts.Count);
            Assert.Equal(expected, handler.Prompts[start]);
            var structured = handler.Prompts[start + 1];
            Assert.StartsWith(expected, structured);
            using var payload = JsonDocument.Parse(structured[structured.IndexOf('{', expected.Length)..]);
            Assert.Equal(source, payload.RootElement.GetProperty("source_language").GetString());
            Assert.Equal("pt-BR", payload.RootElement.GetProperty("target_language").GetString());
            Assert.Equal(line, payload.RootElement.GetProperty("text_original").GetString());
            Assert.StartsWith(expected, handler.Prompts[start + 2]);
        }
    }

    /// <summary>Saved defaults from another editor or platform must send the line only in structured JSON.</summary>
    [Theory]
    [InlineData(Echoglossian.TransEngines.ChatGPT)]
    [InlineData(Echoglossian.TransEngines.OpenRouter)]
    [InlineData(Echoglossian.TransEngines.DeepSeek)]
    [InlineData(Echoglossian.TransEngines.LmStudio)]
    [InlineData(Echoglossian.TransEngines.Ollama)]
    [InlineData(Echoglossian.TransEngines.Gemini)]
    [InlineData(Echoglossian.TransEngines.Claude)]
    public async Task SavedDefault_LineEndingsDoNotDuplicateTheCurrentLine(Echoglossian.TransEngines engine)
    {
        const string line = "Where is the chocobo keeper?";
        var type = new PromptTemplateManager(new Config()).GetPromptTypeForEngine((int)engine);
        var template = PromptTemplateManager.GetDefaultPrompt(type!.Value);
        using var handler = new DialogueServer(engine, review: true);
        var context = new DialogueTranslationContext("Talk", "session", "Guide", []) { Mode = StructuredDialogueMode.Structured };

        foreach (var ending in new[] { "\n", "\r\n" })
        {
            using var transport = new HttpClient(handler, disposeHandler: false);
            var translator = CreateTranslator(engine, new CapturingPluginLog(), transport, template.ReplaceLineEndings(ending));
            await translator.TranslateDialogueAsync(line, "en", "pt-BR", context);
        }

        Assert.Equal(2, handler.Prompts.Count);
        Assert.Equal(handler.Prompts[0], handler.Prompts[1]);
        Assert.Equal(1, handler.Prompts[0].Split(line, StringSplitOptions.None).Length - 1);
        Assert.Contains("\"text_original\":\"" + line + "\"", handler.Prompts[0]);
    }

    /// <summary>Only Auto recovers from a text-only reply with a second request. The same input stays isolated by mode.</summary>
    [Theory]
    [InlineData(Echoglossian.TransEngines.ChatGPT, "tool")]
    [InlineData(Echoglossian.TransEngines.OpenRouter, "tool")]
    [InlineData(Echoglossian.TransEngines.DeepSeek, "json_object")]
    [InlineData(Echoglossian.TransEngines.LmStudio, "json_schema")]
    [InlineData(Echoglossian.TransEngines.Ollama, "json_schema")]
    [InlineData(Echoglossian.TransEngines.Gemini, "gemini_schema")]
    [InlineData(Echoglossian.TransEngines.Claude, "tool")]
    public async Task DialogueMode_OnlyAutoRetriesInvalidStructuredReply(Echoglossian.TransEngines engine, string structuredFormat)
    {
        using var handler = new DialogueServer(engine);
        using var transport = new HttpClient(handler);
        var log = new CapturingPluginLog();
        var translator = CreateTranslator(engine, log, transport);
        var context = new DialogueTranslationContext("Talk", "session", "Krile",
            [new DialogueTranslationTurn("Guide", "RecentTurn", DateTime.UnixEpoch)]);
        var plain = context with { Mode = StructuredDialogueMode.PlainText };
        var strict = context with { Mode = StructuredDialogueMode.Structured };
        var expectedText = new StructuredDialogueTranslationResponse(string.Empty, "Fique perto.");

        Assert.Equal(expectedText, await translator.TranslateDialogueAsync("Stay close.", "en", "pt", plain));
        Assert.Equal(new[] { "plain" }, handler.Formats);
        Assert.Null(await translator.TranslateDialogueAsync("Stay close.", "en", "pt", strict));
        Assert.Equal(new[] { "plain", structuredFormat }, handler.Formats);
        Assert.Contains(log.DebugMessages, message => message.Contains("structured-failure", StringComparison.Ordinal));
        Assert.DoesNotContain(log.DebugMessages, message => message.Contains("structured-fallback", StringComparison.Ordinal));

        Assert.Equal(expectedText, await translator.TranslateDialogueAsync("Stay close.", "en", "pt", context));
        Assert.Equal(new[] { "plain", structuredFormat, structuredFormat, "plain" }, handler.Formats);
        Assert.Contains(log.DebugMessages, message => message.Contains("structured-fallback", StringComparison.Ordinal));
        Assert.All(handler.Prompts, prompt =>
        {
            Assert.Contains("Krile", prompt, StringComparison.Ordinal);
            Assert.Contains("RecentTurn", prompt, StringComparison.Ordinal);
            Assert.Equal(1, prompt.Split("Stay close.", StringSplitOptions.None).Length - 1);
        });
    }

    /// <summary>Validates the review payload and retries an uncached review that omitted the required glossary term.</summary>
    [Theory]
    [InlineData(Echoglossian.TransEngines.ChatGPT)]
    [InlineData(Echoglossian.TransEngines.OpenRouter)]
    [InlineData(Echoglossian.TransEngines.DeepSeek)]
    [InlineData(Echoglossian.TransEngines.LmStudio)]
    [InlineData(Echoglossian.TransEngines.Ollama)]
    [InlineData(Echoglossian.TransEngines.Gemini)]
    [InlineData(Echoglossian.TransEngines.Claude)]
    public async Task Review_UsesCapturedGlossaryAndCachesOnlyCompliantResult(Echoglossian.TransEngines engine)
    {
        using var handler = new DialogueServer(engine, review: true);
        using var transport = new HttpClient(handler);
        var translator = CreateTranslator(engine, new CapturingPluginLog(), transport);
        const string draft = "Fique junto.\n\"Agora!\"";
        var context = new DialogueTranslationContext("Talk", "session", "Guide", [])
        {
            Mode = StructuredDialogueMode.Structured,
            Draft = draft,
            Glossary = [new StructuredDialogueGlossaryEntry("Stay close", "Mantenha-se perto", "Use formal register")],
        };

        Assert.Equal("Fique perto.", await translator.TranslateAsync("Stay close.", "en", "pt", context));
        Assert.Equal("Mantenha-se perto.", await translator.TranslateAsync("Stay close.", "en", "pt", context));
        Assert.Equal(new StructuredDialogueTranslationResponse(string.Empty, "Mantenha-se perto."),
            await translator.TranslateDialogueAsync("Stay close.", "en", "pt", context));

        Assert.Equal(2, handler.Prompts.Count);
        Assert.DoesNotContain("plain", handler.Formats);
        Assert.All(handler.Prompts, prompt =>
        {
            Assert.StartsWith("Review translation_draft in pt against text_original in en.", prompt);
            Assert.Contains("Leave speaker_translated empty.", prompt);
            Assert.DoesNotContain("0|translated speaker", prompt);
            using var document = JsonDocument.Parse(prompt[prompt.IndexOf('{')..]);
            var payload = document.RootElement;
            Assert.Equal("Stay close.", payload.GetProperty("text_original").GetString());
            Assert.Equal(draft, payload.GetProperty("translation_draft").GetString());
            var entry = Assert.Single(payload.GetProperty("glossary").EnumerateArray());
            Assert.Equal("Stay close", entry.GetProperty("source_text").GetString());
            Assert.Equal("Mantenha-se perto", entry.GetProperty("target_text").GetString());
            Assert.Equal("Use formal register", entry.GetProperty("comment").GetString());
        });
    }

    /// <summary>Plain text carries both fields in one request and Auto keeps the same contract on its sole retry.</summary>
    [Theory]
    [InlineData(Echoglossian.TransEngines.ChatGPT)]
    [InlineData(Echoglossian.TransEngines.OpenRouter)]
    [InlineData(Echoglossian.TransEngines.DeepSeek)]
    [InlineData(Echoglossian.TransEngines.LmStudio)]
    [InlineData(Echoglossian.TransEngines.Ollama)]
    [InlineData(Echoglossian.TransEngines.Gemini)]
    [InlineData(Echoglossian.TransEngines.Claude)]
    public async Task NamedDialogue_UsesOneNumberedTextReplyPerMode(Echoglossian.TransEngines engine)
    {
        using var handler = new DialogueServer(engine, answer: @"0|Guia|1|Fique \| perto.\n""Agora!""");
        using var transport = new HttpClient(handler);
        var translator = CreateTranslator(engine, new CapturingPluginLog(), transport);
        var context = new DialogueTranslationContext("BattleTalk", "session", "Guide", [])
        {
            TranslateSpeaker = true,
            Mode = StructuredDialogueMode.PlainText,
        };
        var expected = new StructuredDialogueTranslationResponse("Guia", "Fique | perto.\n\"Agora!\"");

        Assert.Equal(expected, await translator.TranslateDialogueAsync("Stay close.", "en", "pt", context));
        Assert.Equal("plain", Assert.Single(handler.Formats));
        Assert.Equal(expected, await translator.TranslateDialogueAsync(
            "Stay close.", "en", "pt", context with { Mode = StructuredDialogueMode.Auto }));
        Assert.Equal(3, handler.Formats.Count);
        Assert.NotEqual("plain", handler.Formats[1]);
        Assert.Equal("plain", handler.Formats[2]);
        Assert.Equal(handler.Prompts[0], handler.Prompts[2]);
        Assert.Contains("Current speaker: Guide", handler.Prompts[0]);
        Assert.Contains("0|translated speaker|1|translated line", handler.Prompts[0]);
    }

    /// <summary>Preserves the original speaker for a line-only reply and never publishes malformed transport data.</summary>
    [Theory]
    [InlineData("Fique perto.", "", "Fique perto.")]
    [InlineData("\"Fique.\"", "", "\"Fique.\"")]
    [InlineData("Disse \"Fique.\"", "", "Disse \"Fique.\"")]
    [InlineData("[Fique perto.]", "", "[Fique perto.]")]
    [InlineData("0|Guia|1|\"Fique.\"", "Guia", "\"Fique.\"")]
    [InlineData("\"0|Guia|1|Fique.\"", "Guia", "Fique.")]
    [InlineData("\"0|Guia|1|\"Fique.\"\"", "Guia", "\"Fique.\"")]
    [InlineData("\"{\"text_translated\":\"Fique.\"}\"", "", "Fique.")]
    [InlineData("1|Fique perto.", "", "Fique perto.")]
    [InlineData("0||1|Fique perto.", "", "Fique perto.")]
    [InlineData("{\"speaker_translated\":\"Guia\",\"text_translated\":\"Venha.\"}", "Guia", "Venha.")]
    [InlineData("{\"text_translated\":\"Fique.\"}", "", "Fique.")]
    [InlineData("{}", null, null)]
    [InlineData("Aqui está: {\"text_translated\":\"Fique.\"}", null, null)]
    [InlineData("JSON: [{\"text_translated\":\"Fique.\"}]", null, null)]
    [InlineData("0|Guia|1|Nota: {\"speaker_translated\" : \"Guia\"}", null, null)]
    [InlineData("0|Guia|1|", null, null)]
    public async Task NamedDialogue_HandlesPartialOrUnexpectedReplyWithoutRetry(string raw, string? speaker, string? line)
    {
        using var handler = new DialogueServer(Echoglossian.TransEngines.ChatGPT, answer: raw);
        using var transport = new HttpClient(handler);
        var translator = CreateTranslator(Echoglossian.TransEngines.ChatGPT, new CapturingPluginLog(), transport);
        var context = new DialogueTranslationContext("Talk", "session", "Guide", [])
        {
            TranslateSpeaker = true,
            Mode = StructuredDialogueMode.PlainText,
        };

        var response = await translator.TranslateDialogueAsync("Stay close.", "en", "pt", context);

        Assert.Equal(speaker, response?.SpeakerTranslated);
        Assert.Equal(line, response?.TextTranslated);
        Assert.Equal("plain", Assert.Single(handler.Formats));
    }

    /// <summary>Non-dialogue calls retain the previous cleanup of prompt quotation wrappers.</summary>
    [Fact]
    public async Task NonDialogue_KeepsLegacyQuoteNormalization()
    {
        using var handler = new DialogueServer(Echoglossian.TransEngines.ChatGPT, answer: "  \"Venha.\"  ");
        using var transport = new HttpClient(handler);
        var translator = (ITranslator)CreateTranslator(Echoglossian.TransEngines.ChatGPT, new CapturingPluginLog(), transport);

        Assert.Equal("Venha.", await translator.TranslateAsync("Come.", "en", "pt"));
        Assert.Equal("plain", Assert.Single(handler.Formats));
    }

    /// <summary>The dialogue decoder leaves ordinary field batches and JSON content untouched outside dialogue.</summary>
    [Theory]
    [InlineData("0|Guia|1|Venha.")]
    [InlineData("{\"text_translated\":\"Venha.\"}")]
    public async Task NonDialogue_DoesNotInterpretProviderText(string raw)
    {
        using var handler = new DialogueServer(Echoglossian.TransEngines.ChatGPT, answer: raw);
        using var transport = new HttpClient(handler);
        var translator = (ITranslator)CreateTranslator(Echoglossian.TransEngines.ChatGPT, new CapturingPluginLog(), transport);

        Assert.Equal(raw, await translator.TranslateAsync("Come.", "en", "pt"));
        Assert.Equal("plain", Assert.Single(handler.Formats));
        Assert.DoesNotContain("0|translated speaker", Assert.Single(handler.Prompts));
    }

    /// <summary>Provider error bodies must not reach game text, log sinks or structured failure metrics.</summary>
    [Theory]
    [InlineData(Echoglossian.TransEngines.ChatGPT)]
    [InlineData(Echoglossian.TransEngines.OpenRouter)]
    [InlineData(Echoglossian.TransEngines.DeepSeek)]
    [InlineData(Echoglossian.TransEngines.LmStudio)]
    [InlineData(Echoglossian.TransEngines.Ollama)]
    [InlineData(Echoglossian.TransEngines.Gemini)]
    [InlineData(Echoglossian.TransEngines.Claude)]
    public async Task ProviderErrors_ExposeOnlyStatusWithoutResending(Echoglossian.TransEngines engine)
    {
        using var handler = new RejectingServer(engine);
        using var transport = new HttpClient(handler);
        var log = new CapturingPluginLog();
        var translator = CreateTranslator(engine, log, transport);
        var context = new DialogueTranslationContext("Talk", "session", "Guide", []);
        foreach (var mode in new[] { StructuredDialogueMode.PlainText, StructuredDialogueMode.Auto })
        {
            var result = await translator.TranslateAsync("Stay close.", "en", "pt", context with { Mode = mode });
            Assert.True(TranslationFailureTextClassifier.TryClassify(result, out var classification));
            Assert.Equal("llm-authentication-failure", classification!.FailureReason);
            Assert.Contains("HTTP 401", result, StringComparison.Ordinal);
            Assert.DoesNotContain("private-response", result, StringComparison.Ordinal);
        }

        Assert.Equal(2, handler.Count);
        Assert.All(log.DebugMessages.Concat(log.ErrorMessages).Concat(log.WarningMessages), message =>
            Assert.DoesNotContain("private-response", message, StringComparison.Ordinal));
        if (engine is Echoglossian.TransEngines.ChatGPT or Echoglossian.TransEngines.Ollama or Echoglossian.TransEngines.Claude)
        {
            var snapshot = Assert.Single(TranslatorMetricsCollector.GetSnapshots(), item => item.EngineId == (int)engine);
            Assert.Equal("HTTP 401", snapshot.LastStructuredFailureReason);
        }
    }

    /// <summary>Rejects private URL components before the SDK or a recovery request can send user data.</summary>
    [Theory]
    [InlineData(Echoglossian.TransEngines.ChatGPT)]
    [InlineData(Echoglossian.TransEngines.DeepSeek)]
    [InlineData(Echoglossian.TransEngines.OpenRouter)]
    [InlineData(Echoglossian.TransEngines.LmStudio)]
    [InlineData(Echoglossian.TransEngines.Ollama)]
    [InlineData(Echoglossian.TransEngines.Claude)]
    public async Task UnsafeApiRoot_PreventsProviderDispatch(Echoglossian.TransEngines engine)
    {
        foreach (var root in new[]
                 {
                     "https://example.invalid/v1?token=private-value",
                     "https://example.invalid/v1#private-value",
                     "https://private-value@example.invalid/v1",
                 })
        {
            using var handler = new RejectingServer(engine);
            using var transport = new HttpClient(handler);
            var log = new CapturingPluginLog();
            if (engine is Echoglossian.TransEngines.Ollama or Echoglossian.TransEngines.OpenRouter or Echoglossian.TransEngines.LmStudio)
            {
                var exception = Assert.Throws<UriFormatException>(() => CreateTranslator(engine, log, transport, apiRoot: root));
                Assert.DoesNotContain("private-value", exception.Message);
            }
            else
            {
                var translator = CreateTranslator(engine, log, transport, apiRoot: root);
                var result = await translator.TranslateAsync(
                    "Stay close.", "en", "pt", new DialogueTranslationContext("Talk", "session", "Guide", []));
                Assert.False(TranslationResultGuard.IsPersistableTranslation(result));
            }

            Assert.Equal(0, handler.Count);
            Assert.All(log.DebugMessages.Concat(log.ErrorMessages).Concat(log.WarningMessages), message =>
                Assert.DoesNotContain("private-value", message));
        }
    }

    /// <summary>Constructs each SDK with a local HTTP transport and synthetic model settings.</summary>
    private static IDialogueContextAwareTranslator CreateTranslator(
        Echoglossian.TransEngines engine, CapturingPluginLog log, HttpClient transport, string? template = null, string? apiRoot = null)
    {
        var endpoint = apiRoot ?? "https://example.invalid/v1";
        var config = new Config
        {
            ChatGptApiKey = "synthetic",
            ChatGPTBaseUrl = endpoint,
            OpenAILlmModel = "test-model",
            DeepSeekTranslatorApiKey = "synthetic",
            DeepSeekBaseUrl = endpoint,
            DeepSeekModel = "test-model",
            OpenRouterApiKey = "synthetic",
            OpenRouterBaseUrl = endpoint,
            OpenRouterModel = "test-model",
            LmStudioBaseUrl = endpoint,
            LmStudioModel = "test-model",
            OllamaUrl = apiRoot ?? "http://ollama.example",
            OllamaModel = "test-model",
            GeminiTranslatorApiKey = "synthetic",
            GeminiModel = "test-model",
            ClaudeApiKey = "synthetic",
            ClaudeBaseUrl = apiRoot ?? "https://claude.example",
            ClaudeModel = "test-model",
        };
        if (template != null)
        {
            var manager = new PromptTemplateManager(config);
            var type = manager.GetPromptTypeForEngine((int)engine) ?? throw new ArgumentOutOfRangeException(nameof(engine));
            manager.SetPrompt(type, template);
        }

        return engine switch
        {
            Echoglossian.TransEngines.ChatGPT => new ChatGPTTranslator(log, config, new HttpClientPipelineTransport(transport)),
            Echoglossian.TransEngines.DeepSeek => new DeepSeekTranslator(log, config, transport),
            Echoglossian.TransEngines.OpenRouter => new OpenRouterTranslator(log, config, transport),
            Echoglossian.TransEngines.LmStudio => new LmStudioTranslator(log, config, transport),
            Echoglossian.TransEngines.Ollama => new OllamaTranslator(log, config, transport),
            Echoglossian.TransEngines.Gemini => new GeminiTranslator(log, config,
                new Google.GenAI.Types.ClientOptions { HttpClientFactory = () => transport }),
            Echoglossian.TransEngines.Claude => new ClaudeTranslator(log, config, transport),
            _ => throw new ArgumentOutOfRangeException(nameof(engine)),
        };
    }

    /// <summary>Returns an authentication error containing data that cannot appear in diagnostics.</summary>
    private sealed class RejectingServer(Echoglossian.TransEngines engine) : HttpMessageHandler
    {
        internal int Count { get; private set; }

        /// <inheritdoc/>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.Count++;
            var response = engine switch
            {
                Echoglossian.TransEngines.Claude =>
                    """{"type":"error","error":{"type":"authentication_error","message":"private-response"}}""",
                Echoglossian.TransEngines.Gemini =>
                    """{"error":{"code":401,"message":"private-response","status":"UNAUTHENTICATED"}}""",
                _ => """{"error":{"message":"private-response","type":"authentication_error"}}""",
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json"),
            });
        }
    }

    /// <summary>Returns plain text for format tests or a pair of increasingly accurate structured reviews.</summary>
    private sealed class DialogueServer(Echoglossian.TransEngines engine, bool review = false, string? answer = null) : HttpMessageHandler
    {
        internal List<string> Formats { get; } = [];

        internal List<string> Prompts { get; } = [];

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(body);
            this.Formats.Add(GetFormat(document.RootElement));
            this.Prompts.Add(GetPrompt(document.RootElement));
            var fields = new
            {
                speaker_translated = string.Empty,
                text_translated = answer ?? (review && this.Prompts.Count > 1 ? "Mantenha-se perto." : "Fique perto."),
            };
            var text = review ? JsonSerializer.Serialize(fields) : fields.text_translated;
            var reply = engine switch
            {
                Echoglossian.TransEngines.Gemini =>
                    JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text } } } } } }),
                Echoglossian.TransEngines.Claude when review =>
                    JsonSerializer.Serialize(new
                    {
                        type = "message", role = "assistant", id = "msg_test", model = "test-model",
                        usage = new { input_tokens = 6, output_tokens = 2 }, stop_reason = "tool_use", stop_sequence = (string?)null,
                        content = new[] { new { type = "tool_use", id = "toolu_test", name = "submit_dialogue_translation", input = fields } },
                    }),
                Echoglossian.TransEngines.Claude => JsonSerializer.Serialize(new
                {
                    type = "message", role = "assistant", id = "msg_test", model = "test-model",
                    usage = new { input_tokens = 6, output_tokens = 2 }, stop_reason = "end_turn", stop_sequence = (string?)null,
                    content = new[] { new { type = "text", text } },
                }),
                _ => JsonSerializer.Serialize(new
                {
                    id = "chatcmpl-test", created = 1, model = "test-model", @object = "chat.completion",
                    choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = text } } },
                }),
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }

        /// <summary>Reads the decoded prompt from the Messages, Chat Completions or Gemini SDK envelope.</summary>
        private static string GetPrompt(JsonElement body)
        {
            if (body.TryGetProperty("contents", out var contents))
            {
                return contents[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
            }

            var content = body.GetProperty("messages")[0].GetProperty("content");
            return content.ValueKind == JsonValueKind.String ? content.GetString()! : content[0].GetProperty("text").GetString()!;
        }

        /// <summary>Identifies format constraints from provider fields, ignoring words inside the prompt.</summary>
        private static string GetFormat(JsonElement body)
        {
            if (body.TryGetProperty("tools", out _) || body.TryGetProperty("tool_choice", out _))
            {
                return "tool";
            }

            if (body.TryGetProperty("response_format", out var format))
            {
                return format.GetProperty("type").GetString()!;
            }

            return body.TryGetProperty("generationConfig", out var config) &&
                (config.TryGetProperty("responseJsonSchema", out _) || config.TryGetProperty("responseMimeType", out _))
                ? "gemini_schema"
                : "plain";
        }
    }
}

// <copyright file="LlmCapabilityPolicyServiceTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.EFCoreSqlite;
using Echoglossian.DBHelpers;
using Echoglossian.Persistence;
using Echoglossian.Translators;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Helpers;

using Echoglossian.Tests.TestDoubles;

using FluentAssertions;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using OpenAI.Chat;

using Xunit;

using System.Data.Common;

namespace Echoglossian.Tests;

/// <summary>
///     Covers shared runtime policy resolution and persisted capability
///     learning.
/// </summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed partial class LlmCapabilityPolicyServiceTests
{
    /// <summary>Verifies the structured request serialized by the SDK for each model and endpoint.</summary>
    [Theory]
    [InlineData("gpt-6.2-sol", "https://api.openai.com/v1/", true, null)]
    [InlineData("gpt-6.2-sol", "https://API.OPENAI.COM/v1", true, "low")]
    [InlineData("gpt-6.2-sol", "https://api.openai.com/V1", false, "low")]
    [InlineData("gpt-6.2-sol", "https://proxy.example/v1", false, "low")]
    [InlineData("test-model", "https://api.openai.com/v1", false, "low")]
    public async Task ChatGptTranslator_SendsBoundedHistoryThroughSdk(
        string model, string endpoint, bool useResponseSchema, string? savedEffort)
    {
        var config = new Config { ChatGptApiKey = "synthetic", OpenAILlmModel = model, ChatGPTBaseUrl = endpoint };
        config.SetReasoningEffort(new LlmCapabilityScope(
            Echoglossian.TransEngines.ChatGPT, "OpenAI", "https://api.openai.com/v1", "gpt-6.2-sol"), savedEffort);
        var response = new StructuredDialogueResponseHandler(
            """
            {"id":"chatcmpl-test","created":1,"model":"test-model","object":"chat.completion","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"{\"text_translated\":\"Fique perto.\"}"}}]}
            """);
        using var http = new HttpClient(response);
        var translator = new ChatGPTTranslator(
            new NoOpPluginLog(), config, new System.ClientModel.Primitives.HttpClientPipelineTransport(http));

        var translated = await translator.TranslateAsync("Stay close.", "English", "Portuguese", CreateBoundedContext());
        translated.Should().Be("Fique perto.");
        response.RequestBody.Should().Contain("RecentTurn").And.NotContain("DiscardedTurn");
        using var document = System.Text.Json.JsonDocument.Parse(response.RequestBody);
        var body = document.RootElement;
        body.TryGetProperty("tool_choice", out _).Should().Be(!useResponseSchema);
        body.TryGetProperty("tools", out _).Should().Be(!useResponseSchema);
        body.TryGetProperty("response_format", out var format).Should().Be(useResponseSchema);
        body.TryGetProperty("reasoning_effort", out var effort).Should().Be(useResponseSchema && savedEffort != null);
        if (useResponseSchema && savedEffort != null)
        {
            effort.GetString().Should().Be(savedEffort);
        }

        if (useResponseSchema)
        {
            format.GetProperty("type").GetString().Should().Be("json_schema");
            var spec = format.GetProperty("json_schema");
            spec.GetProperty("strict").GetBoolean().Should().BeTrue();
            spec.GetProperty("schema").GetProperty("required").EnumerateArray()
                .Select(field => field.GetString()).Should().BeEquivalentTo("speaker_translated", "text_translated");
            response.RequestBody.Should().NotContain("calling the translation tool");
        }
    }

    /// <summary>
    ///     Ensures unknown capability scopes omit temperature from both plain
    ///     and structured OpenAI-compatible request payloads.
    /// </summary>
    [Fact]
    public void TryAddTemperature_WhenCapabilityIsUnknown_OmitsPlainAndStructuredPayloadFields()
    {
        var scope = LlmCapabilityPolicyService.CreateScope(
            Echoglossian.TransEngines.OpenRouter,
            "OpenRouter",
            "https://openrouter.ai/api/v1",
            "unknown-model");
        var plainPayload = new Dictionary<string, object>
        {
            ["model"] = "unknown-model",
            ["messages"] = Array.Empty<object>(),
        };
        var structuredPayload = new Dictionary<string, object>
        {
            ["model"] = "unknown-model",
            ["messages"] = Array.Empty<object>(),
            ["tools"] = Array.Empty<object>(),
        };

        LlmCapabilityRequestPayloadSanitizer.TryAddTemperature(
            plainPayload,
            scope,
            0.7f).Should().BeFalse();
        LlmCapabilityRequestPayloadSanitizer.TryAddTemperature(
            structuredPayload,
            scope,
            0.7f).Should().BeFalse();

        JsonConvert.SerializeObject(plainPayload).Should().NotContain("temperature");
        JsonConvert.SerializeObject(structuredPayload).Should().NotContain("temperature");
    }

    /// <summary>
    ///     Ensures the official OpenAI default-only model leaves the SDK
    ///     completion option unset.
    /// </summary>
    [Fact]
    public void ChatGptTranslator_WhenTemperatureIsDefaultOnly_LeavesCompletionOptionUnset()
    {
        var translator = new ChatGPTTranslator(
            new NoOpPluginLog(),
            new Config
            {
                ChatGptApiKey = "test-key",
                ChatGPTBaseUrl = "https://api.openai.com/v1",
                OpenAILlmModel = "gpt-5.6-terra",
                ChatGptTemperature = 0.7f,
            });
        var options = new ChatCompletionOptions();

        translator.ApplyTemperaturePolicy(options);

        options.Temperature.Should().BeNull();
    }

    /// <summary>
    ///     Ensures structured ChatGPT requests explicitly disable reasoning
    ///     effort when the effective capability policy marks it unsupported.
    /// </summary>
    [Fact]
    public void ChatGptTranslator_WhenReasoningEffortIsUnsupported_SendsExplicitStructuredDisable()
    {
        var translator = new ChatGPTTranslator(
            new NoOpPluginLog(),
            new Config
            {
                ChatGptApiKey = "test-key",
                ChatGPTBaseUrl = "https://api.openai.com/v1",
                OpenAILlmModel = "gpt-5.6-terra",
            });
        var options = new ChatCompletionOptions();

#pragma warning disable OPENAI001
        options.ReasoningEffortLevel = ChatReasoningEffortLevel.Low;
#pragma warning restore OPENAI001

        var applied = translator.ApplyStructuredReasoningEffortPolicy(options);

        applied.Should().BeTrue();
#pragma warning disable OPENAI001
        options.ReasoningEffortLevel.Should().Be(ChatReasoningEffortLevel.None);
#pragma warning restore OPENAI001
    }

    /// <summary>
    ///     Ensures OpenAI-compatible structured dialogue requests describe the
    ///     actual request shape before dispatch and the validated result after
    ///     completion.
    /// </summary>
    [Fact]
    public async Task OpenRouterTranslator_StructuredDialogue_LogsRequestShapeAndSuccess()
    {
        var pluginLog = new CapturingPluginLog();
        var responseHandler = new StructuredDialogueResponseHandler(
            isStructuredStartLogged: () => pluginLog.DebugMessages.Any(
                message => message.Contains("structured-start", StringComparison.Ordinal)));
        var translator = new OpenRouterTranslator(
            pluginLog,
            new Config
            {
                OpenRouterApiKey = "test-key",
                OpenRouterBaseUrl = "https://openrouter.example/v1",
                OpenRouterModel = "test-model",
            },
            new HttpClient(responseHandler)
            {
                BaseAddress = new Uri("https://openrouter.example/v1/"),
            });

        var translated = await translator.TranslateAsync(
            "Stay close.",
            "English",
            "Portuguese",
            CreateBoundedContext());

        translated.Should().Be("Fique perto.");
        responseHandler.RequestMethod.Should().Be(HttpMethod.Post);
        responseHandler.RequestUri.Should().Be("https://openrouter.example/v1/chat/completions");
        responseHandler.RequestBody.Should().Contain("\"model\":\"test-model\"");
        responseHandler.RequestBody.Should().Contain("\"tool_choice\"");
        responseHandler.RequestBody.Should().Contain("RecentTurn").And.NotContain("DiscardedTurn");
        var parameters = Newtonsoft.Json.Linq.JObject.Parse(responseHandler.RequestBody)["tools"]![0]!["function"]!["parameters"]!;
        parameters["type"]!.Value<string>().Should().Be("object");
        parameters["required"]!.Values<string>().Should().Contain("text_translated");
        responseHandler.StructuredStartWasLoggedAtDispatch.Should().BeTrue();
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-start", StringComparison.Ordinal) &&
                message.Contains("route=chat-completions", StringComparison.Ordinal) &&
                message.Contains("endpointScope=[redacted]", StringComparison.Ordinal) &&
                message.Contains("glossaryApplied=false", StringComparison.Ordinal) &&
                message.Contains("capabilityDecisions=temperature=omitted(unknown)", StringComparison.Ordinal));
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-success", StringComparison.Ordinal) &&
                message.Contains("route=chat-completions", StringComparison.Ordinal) &&
                message.Contains("translatedLength=12", StringComparison.Ordinal));
        pluginLog.DebugMessages.Should().OnlyContain(message =>
            !message.Contains("openrouter.example", StringComparison.Ordinal) &&
            !message.Contains("Stay close.", StringComparison.Ordinal) &&
            !message.Contains("RecentTurn", StringComparison.Ordinal) &&
            !message.Contains("Fique perto.", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Ensures a rejected structured OpenAI-compatible response retains
    ///     enough request-shape detail to diagnose the plain-text fallback.
    /// </summary>
    [Fact]
    public async Task OpenRouterTranslator_WhenStructuredResponseIsRejected_LogsFallbackRequestShape()
    {
        var pluginLog = new CapturingPluginLog();
        var responseHandler = new StructuredDialogueResponseHandler(
            """
            {"id":"test","model":"test-model","created":1,"object":"chat.completion","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"{}"}}]}
            """);
        var translator = new OpenRouterTranslator(
            pluginLog,
            new Config
            {
                OpenRouterApiKey = "test-key",
                OpenRouterBaseUrl = "https://openrouter.example/v1",
                OpenRouterModel = "test-model",
            },
            new HttpClient(responseHandler) { BaseAddress = new Uri("https://openrouter.example/v1/") });

        await translator.TranslateAsync(
            "Stay close.",
            "English",
            "Portuguese",
            CreateBoundedContext());

        responseHandler.RequestBody.Should().Contain("[1] Krile: RecentTurn")
            .And.NotContain("DiscardedTurn").And.NotContain("tool_choice");
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-fallback", StringComparison.Ordinal) &&
                message.Contains("stage=validation", StringComparison.Ordinal) &&
                message.Contains("endpointScope=[redacted]", StringComparison.Ordinal) &&
                message.Contains("route=chat-completions", StringComparison.Ordinal) &&
                message.Contains("glossaryApplied=false", StringComparison.Ordinal) &&
                message.Contains("capabilityDecisions=temperature=omitted(unknown)", StringComparison.Ordinal) &&
                message.Contains("excerpt=[redacted]", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Ensures the default OpenAI structured path records its explicit
    ///     gpt-5.6 parameter decisions without changing provider policy.
    /// </summary>
    [Fact]
    public void ChatGptTranslator_StructuredDefaultRules_UseExplicitCapabilityDecisionTokens()
    {
        var translator = new ChatGPTTranslator(
            new NoOpPluginLog(),
            new Config
            {
                ChatGptApiKey = "test-key",
                ChatGPTBaseUrl = "https://api.openai.com/v1",
                OpenAILlmModel = "gpt-5.6-terra",
                ChatGptTemperature = 0.7f,
            });
        var options = new ChatCompletionOptions();

        translator.ApplyTemperaturePolicy(options).Should().BeFalse();
        translator.ApplyStructuredReasoningEffortPolicy(options).Should().BeTrue();
        var snapshot = LlmCapabilityPolicyService.GetSnapshot(
            LlmCapabilityPolicyService.CreateScope(
                Echoglossian.TransEngines.ChatGPT,
                "OpenAI",
                "https://api.openai.com/v1",
                "gpt-5.6-terra"));

        StructuredDialogueCapabilityDecisionLogFormatter.Format(
            LlmCapabilityParameterName.Temperature,
            snapshot.GetDecision(LlmCapabilityParameterName.Temperature),
            StructuredDialogueCapabilityEmissionMode.OmittedDefaultOnly)
            .Should().Be("temperature=omitted(default-only)");
        StructuredDialogueCapabilityDecisionLogFormatter.Format(
            LlmCapabilityParameterName.ReasoningEffort,
            snapshot.GetDecision(LlmCapabilityParameterName.ReasoningEffort),
            StructuredDialogueCapabilityEmissionMode.ExplicitDisable)
            .Should().Be("reasoning_effort=explicit-none(unsupported)");
    }

    /// <summary>
    ///     Ensures the DeepSeek structured HTTP path emits the same start and
    ///     success shape as the other OpenAI-compatible translators.
    /// </summary>
    [Fact]
    public async Task DeepSeekTranslator_StructuredDialogue_LogsRequestShapeAndSuccess()
    {
        var pluginLog = new CapturingPluginLog();
        var responseHandler = new StructuredDialogueResponseHandler(
            isStructuredStartLogged: () => pluginLog.DebugMessages.Any(
                message => message.Contains("structured-start", StringComparison.Ordinal)));
        var translator = new DeepSeekTranslator(
            pluginLog,
            new Config
            {
                DeepSeekTranslatorApiKey = new string('k', 25),
                DeepSeekBaseUrl = "https://deepseek.example/v1",
                DeepSeekModel = "test-model",
            },
            new HttpClient(responseHandler)
            {
                BaseAddress = new Uri("https://deepseek.example/v1/"),
            });

        var translated = await translator.TranslateAsync(
            "Stay close.",
            "English",
            "Portuguese",
            CreateBoundedContext());

        translated.Should().Be("Fique perto.");
        responseHandler.RequestMethod.Should().Be(HttpMethod.Post);
        responseHandler.RequestUri.Should().Be("https://deepseek.example/v1/chat/completions");
        responseHandler.RequestBody.Should().Contain("\"json_object\"").And.NotContain("\"tool_choice\"");
        responseHandler.RequestBody.Should().Contain("RecentTurn").And.NotContain("DiscardedTurn");
        responseHandler.StructuredStartWasLoggedAtDispatch.Should().BeTrue();
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-start", StringComparison.Ordinal) &&
                message.Contains("provider=DeepSeek", StringComparison.Ordinal) &&
                message.Contains("route=chat-completions", StringComparison.Ordinal));
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-success", StringComparison.Ordinal) &&
                message.Contains("provider=DeepSeek", StringComparison.Ordinal) &&
                message.Contains("translatedLength=12", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Ensures Gemini records the actual generative-language route around
    ///     structured dialogue dispatch and validation.
    /// </summary>
    [Fact]
    public async Task GeminiTranslator_StructuredDialogue_LogsRequestShapeAndSuccess()
    {
        var pluginLog = new CapturingPluginLog();
        var responseHandler = new StructuredDialogueResponseHandler(
            """
            {"candidates":[{"content":{"parts":[{"thought":true,"text":"Synthetic thought."},{"text":"{\"text_translated\":\"Fique perto.\"}"}]}}]}
            """,
            () => pluginLog.DebugMessages.Any(
                message => message.Contains("structured-start", StringComparison.Ordinal)));
        var translator = new GeminiTranslator(
            pluginLog,
            new Config
            {
                GeminiTranslatorApiKey = new string('k', 25),
                GeminiModel = "test-model",
            },
            new Google.GenAI.Types.ClientOptions { HttpClientFactory = () => new HttpClient(responseHandler) });

        var translated = await translator.TranslateAsync(
            "Stay close.",
            "English",
            "Portuguese",
            CreateBoundedContext());

        translated.Should().Be("Fique perto.");
        responseHandler.RequestUri.Should().Contain("v1beta/models/test-model:generateContent");
        responseHandler.RequestBody.Should().Contain("RecentTurn").And.NotContain("DiscardedTurn");
        using var document = System.Text.Json.JsonDocument.Parse(responseHandler.RequestBody);
        var generation = document.RootElement.GetProperty("generationConfig");
        generation.GetProperty("responseMimeType").GetString().Should().Be("application/json");
        generation.GetProperty("responseJsonSchema").GetProperty("required").EnumerateArray()
            .Select(field => field.GetString()).Should().BeEquivalentTo("text_translated", "speaker_translated");
        generation.TryGetProperty("temperature", out _).Should().BeFalse();
        responseHandler.StructuredStartWasLoggedAtDispatch.Should().BeTrue();
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-start", StringComparison.Ordinal) &&
                message.Contains("provider=Gemini", StringComparison.Ordinal) &&
                message.Contains("route=v1beta-models-test-model-generatecontent", StringComparison.Ordinal) &&
                message.Contains("capabilityDecisions=temperature=omitted(unknown)", StringComparison.Ordinal));
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-success", StringComparison.Ordinal) &&
                message.Contains("provider=Gemini", StringComparison.Ordinal) &&
                message.Contains("route=v1beta-models-test-model-generatecontent", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Ensures Claude records its Messages API request shape around
    ///     structured tool output validation.
    /// </summary>
    [Fact]
    public async Task ClaudeTranslator_StructuredDialogue_LogsRequestShapeAndSuccess()
    {
        var pluginLog = new CapturingPluginLog();
        var responseHandler = new StructuredDialogueResponseHandler(
            """
            {"id":"msg_test","role":"assistant","type":"message","model":"test-model","stop_reason":"tool_use","stop_sequence":null,"usage":{"input_tokens":12,"output_tokens":9},"content":[{"type":"tool_use","id":"toolu_test","name":"submit_dialogue_translation","input":{"text_translated":"Fique perto.","speaker_translated":"Krile"}}]}
            """,
            () => pluginLog.DebugMessages.Any(
                message => message.Contains("structured-start", StringComparison.Ordinal)));
        var translator = new ClaudeTranslator(
            pluginLog,
            new Config
            {
                ClaudeApiKey = "test-key",
                ClaudeBaseUrl = "https://claude.example/gateway",
                ClaudeModel = "test-model",
            },
            new HttpClient(responseHandler));

        var translated = await translator.TranslateAsync(
            "Stay close.",
            "English",
            "Portuguese",
            CreateBoundedContext());

        translated.Should().Be("Fique perto.");
        responseHandler.RequestUri.Should().Be("https://claude.example/gateway/v1/messages");
        using var document = System.Text.Json.JsonDocument.Parse(responseHandler.RequestBody);
        var body = document.RootElement;
        body.GetProperty("model").GetString().Should().Be("test-model");
        body.GetProperty("max_tokens").GetInt32().Should().Be(1024);
        body.GetProperty("tool_choice").GetProperty("name").GetString().Should().Be("submit_dialogue_translation");
        body.GetProperty("tools")[0].GetProperty("input_schema").GetProperty("type").GetString().Should().Be("object");
        body.TryGetProperty("temperature", out _).Should().BeFalse();
        responseHandler.RequestBody.Should().Contain("RecentTurn").And.NotContain("DiscardedTurn");
        responseHandler.StructuredStartWasLoggedAtDispatch.Should().BeTrue();
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-start", StringComparison.Ordinal) &&
                message.Contains("provider=Anthropic", StringComparison.Ordinal) &&
                message.Contains("route=v1-messages", StringComparison.Ordinal) &&
                message.Contains("capabilityDecisions=temperature=omitted(unknown)", StringComparison.Ordinal));
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-success", StringComparison.Ordinal) &&
                message.Contains("provider=Anthropic", StringComparison.Ordinal) &&
                message.Contains("route=v1-messages", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Ensures Claude fallback diagnostics retain the scope-derived
    ///     Anthropic provider identity and active capability decisions.
    /// </summary>
    [Fact]
    public async Task ClaudeTranslator_WhenStructuredResponseIsRejected_LogsScopeProviderAndDecision()
    {
        var pluginLog = new CapturingPluginLog();
        var handler = new StructuredDialogueResponseHandler(
            """
            {"id":"msg_test","role":"assistant","type":"message","model":"test-model","stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":8,"output_tokens":3},"content":[{"type":"text","text":"Fique "},{"type":"text","text":"perto."}]}
            """);
        var translator = new ClaudeTranslator(
            pluginLog,
            new Config
            {
                ClaudeApiKey = "test-key",
                ClaudeBaseUrl = "https://claude.example",
                ClaudeModel = "test-model",
            },
            new HttpClient(handler));

        var translated = await translator.TranslateAsync(
            "Stay close.",
            "English",
            "Portuguese",
            CreateBoundedContext());

        translated.Should().Be("Fique perto.");
        handler.RequestBody.Should().Contain("RecentTurn").And.NotContain("DiscardedTurn").And.NotContain("tool_choice");
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-fallback", StringComparison.Ordinal) &&
                message.Contains("provider=Anthropic", StringComparison.Ordinal) &&
                message.Contains("route=v1-messages", StringComparison.Ordinal) &&
                message.Contains("capabilityDecisions=temperature=omitted(unknown)", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Ensures Ollama records the compatible endpoint used by its structured
    ///     JSON-schema request.
    /// </summary>
    [Fact]
    public async Task OllamaTranslator_StructuredDialogue_LogsRequestShapeAndSuccess()
    {
        var pluginLog = new CapturingPluginLog();
        var responseHandler = new StructuredDialogueResponseHandler(
            """
            {"id":"chatcmpl-test","created":1,"model":"test-model","object":"chat.completion","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"{\"speaker_translated\":\"\",\"text_translated\":\"Fique perto.\"}"}}]}
            """,
            () => pluginLog.DebugMessages.Any(
                message => message.Contains("structured-start", StringComparison.Ordinal)));
        using var transport = new HttpClient(responseHandler);
        var translator = new OllamaTranslator(
            pluginLog,
            new Config
            {
                OllamaUrl = "http://ollama.example",
                OllamaModel = "test-model",
            },
            transport);

        var translated = await translator.TranslateAsync(
            "Stay close.",
            "English",
            "Portuguese",
            CreateBoundedContext());

        translated.Should().Be("Fique perto.");
        responseHandler.RequestUri.Should().Be("http://ollama.example/v1/chat/completions");
        using var payload = System.Text.Json.JsonDocument.Parse(responseHandler.RequestBody);
        var format = payload.RootElement.GetProperty("response_format");
        format.GetProperty("type").GetString().Should().Be("json_schema");
        format.GetProperty("json_schema").GetProperty("schema").GetProperty("type").GetString().Should().Be("object");
        responseHandler.RequestBody.Should().Contain("RecentTurn").And.NotContain("DiscardedTurn");
        responseHandler.StructuredStartWasLoggedAtDispatch.Should().BeTrue();
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-start", StringComparison.Ordinal) &&
                message.Contains("provider=Ollama", StringComparison.Ordinal) &&
                message.Contains("route=chat-completions", StringComparison.Ordinal) &&
                message.Contains("capabilityDecisions=temperature=omitted(unknown)", StringComparison.Ordinal));
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-success", StringComparison.Ordinal) &&
                message.Contains("provider=Ollama", StringComparison.Ordinal) &&
                message.Contains("route=chat-completions", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Ensures LM Studio records its OpenAI-compatible chat-completions
    ///     route around structured dialogue dispatch and validation.
    /// </summary>
    [Fact]
    public async Task LmStudioTranslator_StructuredDialogue_LogsRequestShapeAndSuccess()
    {
        var pluginLog = new CapturingPluginLog();
        var responseHandler = new StructuredDialogueResponseHandler(
            isStructuredStartLogged: () => pluginLog.DebugMessages.Any(
                message => message.Contains("structured-start", StringComparison.Ordinal)));
        var translator = new LmStudioTranslator(
            pluginLog,
            new Config
            {
                LmStudioBaseUrl = "http://lmstudio.example/v1",
                LmStudioModel = "test-model",
            },
            new HttpClient(responseHandler)
            {
                BaseAddress = new Uri("http://lmstudio.example/v1/"),
            });

        var translated = await translator.TranslateAsync(
            "Stay close.",
            "English",
            "Portuguese",
            CreateBoundedContext());

        translated.Should().Be("Fique perto.");
        responseHandler.RequestUri.Should().Be("http://lmstudio.example/v1/chat/completions");
        responseHandler.RequestBody.Should().Contain("RecentTurn").And.NotContain("DiscardedTurn");
        var format = Newtonsoft.Json.Linq.JObject.Parse(responseHandler.RequestBody)["response_format"]!;
        format["json_schema"]!["schema"]!["properties"]!["text_translated"]!["type"]!.Value<string>().Should().Be("string");
        responseHandler.StructuredStartWasLoggedAtDispatch.Should().BeTrue();
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-start", StringComparison.Ordinal) &&
                message.Contains("provider=LmStudio", StringComparison.Ordinal) &&
                message.Contains("route=chat-completions", StringComparison.Ordinal) &&
                message.Contains("capabilityDecisions=temperature=omitted(unknown)", StringComparison.Ordinal));
        pluginLog.DebugMessages.Should().ContainSingle(
            message => message.Contains("structured-success", StringComparison.Ordinal) &&
                message.Contains("provider=LmStudio", StringComparison.Ordinal) &&
                message.Contains("route=chat-completions", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Ensures structured ChatGPT requests retain a configured reasoning
    ///     effort only when the effective capability policy supports it.
    /// </summary>
    [Fact]
    public void ChatGptTranslator_WhenReasoningEffortIsSupported_RetainsStructuredOption()
    {
        LlmCapabilityCacheManager.Clear();
        try
        {
            LlmCapabilityCacheManager.PublishRule(
                LlmCapabilityRuleDefinition.ExactModel(
                    Echoglossian.TransEngines.ChatGPT.ToString(),
                    "OpenAI",
                    "https://api.openai.com/v1",
                    "test-model",
                    LlmCapabilityParameterName.ReasoningEffort,
                    LlmCapabilitySupportState.Supported));
            var translator = new ChatGPTTranslator(
                new NoOpPluginLog(),
                new Config
                {
                    ChatGptApiKey = "test-key",
                    ChatGPTBaseUrl = "https://api.openai.com/v1",
                    OpenAILlmModel = "test-model",
                });
            var options = new ChatCompletionOptions();

#pragma warning disable OPENAI001
            options.ReasoningEffortLevel = ChatReasoningEffortLevel.Low;
#pragma warning restore OPENAI001

            var applied = translator.ApplyStructuredReasoningEffortPolicy(options);

            applied.Should().BeTrue();
#pragma warning disable OPENAI001
            options.ReasoningEffortLevel.Should().Be(ChatReasoningEffortLevel.Low);
#pragma warning restore OPENAI001
        }
        finally
        {
            LlmCapabilityCacheManager.Clear();
        }
    }

    /// <summary>
    ///     Ensures production DeepSeek and LM Studio base addresses preserve
    ///     their configured API-version segment for relative request routes.
    /// </summary>
    [Fact]
    public void OpenAiCompatibleTranslators_WhenBaseUrlLacksTrailingSlash_PreserveVersionSegment()
    {
        var deepSeekTranslator = new DeepSeekTranslator(
            new NoOpPluginLog(),
            new Config
            {
                DeepSeekTranslatorApiKey = new string('k', 25),
                DeepSeekBaseUrl = "https://deepseek.example/v1",
            });
        var lmStudioTranslator = new LmStudioTranslator(
            new NoOpPluginLog(),
            new Config
            {
                LmStudioBaseUrl = "http://lmstudio.example/v1",
            });

        this.GetHttpClient(deepSeekTranslator).BaseAddress.Should().Be(
            new Uri("https://deepseek.example/v1/"));
        this.GetHttpClient(lmStudioTranslator).BaseAddress.Should().Be(
            new Uri("http://lmstudio.example/v1/"));
    }

    /// <summary>
    ///     Ensures a reasoning-effort rejection is promoted only for the exact
    ///     model that returned the structured tool-calling error.
    /// </summary>
    [Fact]
    public async Task LearnFromProviderFailure_WithReasoningEffort400_PromotesExactModelFeedback()
    {
        await this.WithTemporaryConfigurationDirectoryAsync(async _ =>
        {
            var scope = new LlmCapabilityScope(
                Echoglossian.TransEngines.ChatGPT,
                "OpenAI",
                "https://api.openai.com/v1",
                "gpt-5.6-terra");

            var result = await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
                scope,
                LlmCapabilityParameterName.ReasoningEffort,
                400,
                "Function tools with reasoning_effort are not supported for gpt-5.6-terra in v1/chat/completions");

            result.ObservationRecorded.Should().BeTrue();
            result.RulePromoted.Should().BeTrue();

            using var context = new EchoglossianDbContext(_);
            context.LlmModelCapabilityObservations.Should().ContainSingle(
                observation => observation.ModelId == "gpt-5.6-terra" &&
                    observation.ParameterName == LlmCapabilityParameterName.ReasoningEffort.ToString());
            context.LlmModelCapabilityRules.Should().ContainSingle(
                rule => rule.MatchType == LlmCapabilityRuleMatchType.ExactModel.ToString() &&
                    rule.MatchValue == "gpt-5.6-terra" &&
                    rule.ParameterName == LlmCapabilityParameterName.ReasoningEffort.ToString() &&
                    rule.SupportState == LlmCapabilitySupportState.Unsupported.ToString());
        });
    }

    /// <summary>
    ///     Ensures scope creation normalizes provider, endpoint, and model
    ///     identity before resolution.
    /// </summary>
    [Fact]
    public void CreateScope_NormalizesLookupIdentity()
    {
        var scope = LlmCapabilityPolicyService.CreateScope(
            Echoglossian.TransEngines.ChatGPT,
            " OpenAI ",
            " https://api.openai.com/v1/ ",
            " gpt-5.6-terra ");

        scope.ProviderScope.Should().Be("OpenAI");
        scope.EndpointScope.Should().Be("https://api.openai.com/v1");
        scope.ModelId.Should().Be("gpt-5.6-terra");
    }

    /// <summary>Reads the existing lowercase settings key and honors old observations regardless of host case.</summary>
    [Theory]
    [InlineData("https://API.OPENAI.COM/v1", "OpenAI", true)]
    [InlineData("https://api.openai.com/V1", "OpenAI", false)]
    [InlineData("https://api.openai.com/v1", "OpenAI-Compatible", false)]
    [InlineData("https://proxy.example/v1", "OpenAI", false)]
    public void CreateScope_OpenAiEffortHonorsOnlyMatchingLegacyRules(
        string ruleEndpoint, string ruleProvider, bool rejected)
    {
        var config = JsonConvert.DeserializeObject<Config>(
            """{"ReasoningEffortByModel":{"ChatGPT|OpenAI|https://api.openai.com/v1|gpt-6.2-sol":"low"}}""")!;
        var scope = LlmCapabilityPolicyService.CreateScope(
            Echoglossian.TransEngines.ChatGPT, "OpenAI", " HTTPS://Api.OpenAI.com/v1/ ", "gpt-6.2-sol");
        var rejection = LlmCapabilityRuleDefinition.ExactModel(
            "ChatGPT", ruleProvider, ruleEndpoint, scope.ModelId, LlmCapabilityParameterName.ReasoningEffort,
            LlmCapabilitySupportState.Unsupported, source: "Observed400");

        var snapshot = LlmCapabilityResolver.Resolve(scope, [rejection]);

        Assert.Equal("https://api.openai.com/v1", scope.EndpointScope);
        Assert.Equal("low", config.GetSavedReasoningEffort(scope));
        Assert.Equal(rejected ? LlmCapabilitySupportState.Unsupported : LlmCapabilitySupportState.Supported,
            snapshot.GetDecision(LlmCapabilityParameterName.ReasoningEffort).SupportState);
        Assert.Equal(rejected ? null : "low", config.GetReasoningEffort(scope, snapshot));
    }

    /// <summary>Official host case preserves saved effort and matching provider rejections on each exact API root.</summary>
    [Theory]
    [InlineData(Echoglossian.TransEngines.DeepSeek, "DeepSeek", "api.deepseek.com", "", "deepseek-flash")]
    [InlineData(Echoglossian.TransEngines.DeepSeek, "DeepSeek", "api.deepseek.com", "/v1", "deepseek-flash")]
    [InlineData(Echoglossian.TransEngines.Claude, "Anthropic", "api.anthropic.com", "", "claude-sonnet-4-6")]
    [InlineData(Echoglossian.TransEngines.Gemini, "Gemini", "generativelanguage.googleapis.com", "", "gemini-3-flash-preview")]
    public void CreateScope_OfficialHostCasePreservesEffortAndProviderRejections(
        Echoglossian.TransEngines engine, string provider, string host, string path, string model)
    {
        var canonical = $"https://{host}{path}";
        var variant = $"HTTPS://{host.ToUpperInvariant()}{path}";
        var config = new Config();
        config.SetReasoningEffort(new LlmCapabilityScope(engine, provider, canonical, model), "low");
        var scope = LlmCapabilityPolicyService.CreateScope(engine, provider, variant, model);
        var rejection = LlmCapabilityRuleDefinition.ExactModel(
            engine.ToString(), provider, variant, model, LlmCapabilityParameterName.ReasoningEffort,
            LlmCapabilitySupportState.Unsupported, source: "Observed400");

        Assert.Equal(canonical, scope.EndpointScope);
        Assert.Equal("low", config.GetReasoningEffort(scope, LlmCapabilityResolver.Resolve(scope, [])));
        Assert.Null(config.GetReasoningEffort(scope, LlmCapabilityResolver.Resolve(scope, [rejection])));
    }

    /// <summary>Rejects alternate profiles and URLs that merely resemble official API roots.</summary>
    [Theory]
    [InlineData(Echoglossian.TransEngines.DeepSeek, "DeepSeek", "https://API.DEEPSEEK.COM/V1", "deepseek-flash")]
    [InlineData(Echoglossian.TransEngines.DeepSeek, "DeepSeek", "https://API.DEEPSEEK.COM/tenant/../v1", "deepseek-flash")]
    [InlineData(Echoglossian.TransEngines.DeepSeek, "DeepSeek", "https://API.DEEPSEEK.COM:443/v1", "deepseek-flash")]
    [InlineData(Echoglossian.TransEngines.DeepSeek, "DeepSeek", "https://API.DEEPSEEK.COM/v1?x=1", "deepseek-flash")]
    [InlineData(Echoglossian.TransEngines.DeepSeek, "Custom", "https://API.DEEPSEEK.COM/v1", "deepseek-flash")]
    [InlineData(Echoglossian.TransEngines.Claude, "Anthropic", "http://API.ANTHROPIC.COM", "claude-sonnet-4-6")]
    [InlineData(Echoglossian.TransEngines.Claude, "Anthropic", "https://user@API.ANTHROPIC.COM", "claude-sonnet-4-6")]
    [InlineData(Echoglossian.TransEngines.Claude, "Anthropic", "https://API.ANTHROPIC.COM/v1", "claude-sonnet-4-6")]
    [InlineData(Echoglossian.TransEngines.Gemini, "Gemini", "https://PROXY.EXAMPLE", "gemini-3-flash-preview")]
    [InlineData(Echoglossian.TransEngines.Gemini, "Gemini", "https://GENERATIVELANGUAGE.GOOGLEAPIS.COM#x", "gemini-3-flash-preview")]
    public void CreateScope_AlternateRoutesDoNotInheritOfficialEffort(
        Echoglossian.TransEngines engine, string provider, string endpoint, string model)
    {
        var scope = LlmCapabilityPolicyService.CreateScope(engine, provider, endpoint, model);
        var snapshot = LlmCapabilityResolver.Resolve(scope, []);

        Assert.Equal(endpoint, scope.EndpointScope);
        Assert.Empty(LlmCapabilityStaticCatalog.GetReasoningEffortLevels(scope, snapshot).ToArray());
        Assert.Equal(LlmCapabilitySupportState.Unknown,
            snapshot.GetDecision(LlmCapabilityParameterName.ReasoningEffort).SupportState);
    }

    /// <summary>Custom or noncanonical routes retain their original identity and receive no official defaults.</summary>
    [Theory]
    [InlineData("OpenAI-Compatible", "https://API.OPENAI.COM/v1")]
    [InlineData("OpenAI", "https://API.OPENAI.COM/V1")]
    [InlineData("OpenAI", "https://API.OPENAI.COM:8443/v1")]
    [InlineData("OpenAI", "https://API.OPENAI.COM/tenant/../v1")]
    [InlineData("OpenAI", "https://PROXY.EXAMPLE/Tenant/v1")]
    public void CreateScope_DoesNotBroadenOpenAiCapabilities(string provider, string endpoint)
    {
        var scope = LlmCapabilityPolicyService.CreateScope(
            Echoglossian.TransEngines.ChatGPT, provider, endpoint, "gpt-6.2-sol");
        var snapshot = LlmCapabilityResolver.Resolve(scope, []);

        Assert.Equal(endpoint, scope.EndpointScope);
        Assert.False(LlmCapabilityStaticCatalog.UsesOpenAiResponseSchema(scope));
        Assert.Empty(LlmCapabilityStaticCatalog.GetReasoningEffortLevels(scope, snapshot).ToArray());
        Assert.Equal(LlmCapabilitySupportState.Unknown,
            snapshot.GetDecision(LlmCapabilityParameterName.ReasoningEffort).SupportState);
    }

    /// <summary>
    ///     Ensures unsupported temperature is omitted from the outbound
    ///     provider payload.
    /// </summary>
    [Fact]
    public void TryResolveTemperature_WithUnsupportedDecision_OmitsPayloadValue()
    {
        var scope = LlmCapabilityPolicyService.CreateScope(
            Echoglossian.TransEngines.ChatGPT,
            "OpenAI",
            "https://api.openai.com/v1",
            "gpt-5.6-terra");

        var resolved = LlmCapabilityPolicyService.TryResolveTemperature(
            scope,
            0.7f,
            out var sanitizedValue,
            out var decision);

        resolved.Should().BeFalse();
        sanitizedValue.Should().Be(default);
        decision.SupportState.Should().Be(LlmCapabilitySupportState.Unsupported);
    }

    /// <summary>
    ///     Ensures a clearly classified provider rejection is persisted and
    ///     promoted for the exact model only.
    /// </summary>
    [Fact]
    public async Task LearnFromProviderFailure_WithClassifiedTemperature400_PromotesExactModelOnly()
    {
        await this.WithTemporaryConfigurationDirectoryAsync(async configDir =>
        {
            var scope = new LlmCapabilityScope(
                Echoglossian.TransEngines.ChatGPT,
                "OpenAI",
                "https://api.openai.com/v1",
                "gpt-5.6-terra");

            var result = await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
                scope,
                LlmCapabilityParameterName.Temperature,
                400,
                "{ \"error\": { \"message\": \"Unsupported value: 'temperature' does not support 0.7 with this model.\" } }");

            result.ObservationRecorded.Should().BeTrue();
            result.RulePromoted.Should().BeTrue();
            result.FailureKind.Should().Be("unsupported-parameter");
            LlmCapabilityCacheManager.GetRuleDefinitions().Should().ContainSingle(
                rule => rule.MatchType == LlmCapabilityRuleMatchType.ExactModel &&
                    rule.MatchValue == "gpt-5.6-terra" &&
                    rule.ParameterName == LlmCapabilityParameterName.Temperature);

            using var context = new EchoglossianDbContext(configDir);
            context.LlmModelCapabilityRules.Should().ContainSingle(
                rule => rule.MatchType == LlmCapabilityRuleMatchType.ExactModel.ToString() &&
                    rule.MatchValue == "gpt-5.6-terra");
            context.LlmModelCapabilityRules.Should().NotContain(
                rule => rule.MatchType == LlmCapabilityRuleMatchType.FamilyPrefix.ToString());
        });
    }

    /// <summary>
    ///     Ensures learning does not persist an observation or rule when the
    ///     provider did not identify the active model.
    /// </summary>
    [Fact]
    public async Task LearnFromProviderFailure_WithBlankModelId_DoesNotPersistCapabilityFeedback()
    {
        await this.WithTemporaryConfigurationDirectoryAsync(async configDir =>
        {
            var result = await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
                new LlmCapabilityScope(
                    Echoglossian.TransEngines.ChatGPT,
                    "OpenAI",
                    "https://api.openai.com/v1",
                    " "),
                LlmCapabilityParameterName.Temperature,
                400,
                "{ \"error\": { \"message\": \"Unsupported parameter: temperature.\" } }");

            result.ObservationRecorded.Should().BeFalse();
            result.RulePromoted.Should().BeFalse();
            LlmCapabilityCacheManager.GetRuleDefinitions().Should().BeEmpty();

            using var context = new EchoglossianDbContext(configDir);
            context.Database.Migrate();
            context.LlmModelCapabilityObservations.Should().BeEmpty();
            context.LlmModelCapabilityRules.Should().BeEmpty();
        });
    }

    /// <summary>
    ///     Ensures recurring ambiguous provider failures do not grow the
    ///     persisted observation table.
    /// </summary>
    [Fact]
    public async Task LearnFromProviderFailure_WithRepeatedAmbiguous400_DeduplicatesObservation()
    {
        await this.WithTemporaryConfigurationDirectoryAsync(async configDir =>
        {
            var scope = new LlmCapabilityScope(
                Echoglossian.TransEngines.ChatGPT,
                "OpenAI",
                "https://api.openai.com/v1",
                "gpt-5.6-terra");

            await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
                scope,
                LlmCapabilityParameterName.Temperature,
                400,
                "{ \"error\": { \"message\": \"Request could not be processed.\" } }");
            await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
                scope,
                LlmCapabilityParameterName.Temperature,
                400,
                "{ \"error\": { \"message\": \"Request could not be processed.\" } }");

            using var context = new EchoglossianDbContext(configDir);
            context.LlmModelCapabilityObservations.Should().ContainSingle();
        });
    }

    /// <summary>
    ///     Ensures discovered models inherit known family policy into
    ///     exact-model persisted overlays.
    /// </summary>
    [Fact]
    public async Task PromoteDiscoveredModels_WithStaticFamilyRule_PersistsExactModelOverlay()
    {
        await this.WithTemporaryConfigurationDirectoryAsync(async configDir =>
        {
            await LlmCapabilityRefreshPromoter.PromoteDiscoveredModelsAsync(
                Echoglossian.TransEngines.ChatGPT,
                "OpenAI",
                "https://api.openai.com/v1",
                ["gpt-5.6-terra"],
                DateTime.UtcNow);

            using var context = new EchoglossianDbContext(configDir);
            context.LlmModelCapabilityRules.Should().ContainSingle(rule =>
                rule.MatchType == LlmCapabilityRuleMatchType.ExactModel.ToString() &&
                rule.MatchValue == "gpt-5.6-terra" &&
                rule.ParameterName == LlmCapabilityParameterName.Temperature.ToString() &&
                rule.SupportState == LlmCapabilitySupportState.Unsupported.ToString());
        });
    }

    /// <summary>
    ///     Ensures Gemini 3 discoveries inherit the committed family policy
    ///     into an exact-model overlay.
    /// </summary>
    [Fact]
    public async Task PromoteDiscoveredModels_WithGemini3Model_CreatesExactRuleFromFamilyDefault()
    {
        await this.WithTemporaryConfigurationDirectoryAsync(async _ =>
        {
            await LlmCapabilityRefreshPromoter.PromoteDiscoveredModelsAsync(
                Echoglossian.TransEngines.Gemini,
                "Gemini",
                "https://generativelanguage.googleapis.com",
                ["gemini-3-pro"],
                new DateTime(2026, 8, 12, 12, 0, 0, DateTimeKind.Utc));

            LlmCapabilityCacheManager.GetRuleDefinitions()
                .Should()
                .Contain(rule => rule.MatchValue == "gemini-3-pro");
        });
    }

    /// <summary>
    ///     Runs an action with an isolated persisted capability database.
    /// </summary>
    /// <param name="action">The action that exercises the policy service.</param>
    private void WithTemporaryConfigurationDirectory(Action<string> action)
    {
        var configDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var originalConfigDirectory = Echoglossian.ConfigDirectory;
        Directory.CreateDirectory(configDir);
        Echoglossian.ConfigDirectory = configDir;
        LlmCapabilityCacheManager.Clear();

        try
        {
            action(configDir);
        }
        finally
        {
            LlmCapabilityCacheManager.Clear();
            Echoglossian.ConfigDirectory = originalConfigDirectory;
            SqliteConnection.ClearAllPools();
            Directory.Delete(configDir, recursive: true);
        }
    }

    /// <summary>
    ///     Ensures learning reports a failed persistence outcome when the
    ///     process-lifetime observation writer is unavailable.
    /// </summary>
    [Fact]
    public async Task LearnFromProviderFailureAsync_WhenAdmissionRejects_ReportsPersistenceFailed()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var original = Echoglossian.ConfigDirectory;
        Directory.CreateDirectory(directory);
        Echoglossian.ConfigDirectory = directory;
        LlmCapabilityCacheManager.Clear();
        try
        {
            var result = await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
                new LlmCapabilityScope(Echoglossian.TransEngines.ChatGPT, "OpenAI", "https://api.openai.com/v1", "gpt-test"),
                LlmCapabilityParameterName.Temperature,
                400,
                "Request could not be processed.");
            result.ObservationRecorded.Should().BeFalse();
            result.RulePromoted.Should().BeFalse();
            result.FailureKind.Should().Be("persistence-failed");
            LlmCapabilityCacheManager.GetObservationDefinitions().Should().BeEmpty();
        }
        finally
        {
            PluginRuntimeFileLog.FlushForTests();
            PluginRuntimeFileLog.ResetForTests();
            LlmCapabilityCacheManager.Clear();
            Echoglossian.ConfigDirectory = original;
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    ///     Ensures awaited learning cannot report a recorded observation before
    ///     its SQLite transaction commits.
    /// </summary>
    [Fact]
    public async Task LearnFromProviderFailureAsync_ReportsObservationOnlyAfterCommit()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var original = Echoglossian.ConfigDirectory;
        var gate = new CommitGateInterceptor();
        Directory.CreateDirectory(directory);
        Echoglossian.ConfigDirectory = directory;
        var factory = new InterceptingFactory(Path.Combine(directory, "Echoglossian.db"), gate);
        var coordinator = new PersistenceCoordinator(factory);
        var writer = new LlmCapabilityPersistenceWriter(coordinator);
        LlmCapabilityCacheManager.Clear();
        try
        {
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
            }

            gate.Enabled = true;
            LlmCapabilityPersistenceRuntime.Register(writer);
            var learning = LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
                new LlmCapabilityScope(Echoglossian.TransEngines.ChatGPT, "OpenAI", "https://api.openai.com/v1", "gpt-test"),
                LlmCapabilityParameterName.Temperature,
                400,
                "Request could not be processed.");
            await gate.CommitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            learning.IsCompleted.Should().BeFalse();
            LlmCapabilityCacheManager.GetObservationDefinitions().Should().BeEmpty();
            await using (var context = await factory.CreateDbContextAsync())
            {
                (await context.LlmModelCapabilityObservations.CountAsync()).Should().Be(0);
            }

            gate.ReleaseCommit.SetResult(true);
            var result = await learning;
            result.ObservationRecorded.Should().BeTrue();
            result.RulePromoted.Should().BeFalse();
            result.FailureKind.Should().Be("ambiguous-client-error");
            LlmCapabilityCacheManager.GetObservationDefinitions().Should().ContainSingle();
            await using (var context = await factory.CreateDbContextAsync())
            {
                (await context.LlmModelCapabilityObservations.CountAsync()).Should().Be(1);
            }
        }
        finally
        {
            gate.ReleaseCommit.TrySetResult(true);
            LlmCapabilityPersistenceRuntime.Unregister(writer);
            await coordinator.DisposeAsync();
            PluginRuntimeFileLog.FlushForTests();
            PluginRuntimeFileLog.ResetForTests();
            LlmCapabilityCacheManager.Clear();
            Echoglossian.ConfigDirectory = original;
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    ///     Runs an asynchronous action with the real observation runtime
    ///     registered.
    /// </summary>
    /// <param name="action">The asynchronous action that exercises learning.</param>
    private async Task WithTemporaryConfigurationDirectoryAsync(Func<string, Task> action)
    {
        var configDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var originalConfigDirectory = Echoglossian.ConfigDirectory;
        Directory.CreateDirectory(configDir);
        Echoglossian.ConfigDirectory = configDir;
        LlmCapabilityCacheManager.Clear();
        var factory = new EchoglossianDbContextRuntimeFactory(configDir);
        var coordinator = new PersistenceCoordinator(factory);
        var writer = new LlmCapabilityPersistenceWriter(coordinator);
        LlmCapabilityPersistenceRuntime.Register(writer);
        try
        {
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
            }
            await writer.PreloadAsync();
            await action(configDir);
        }
        finally
        {
            LlmCapabilityPersistenceRuntime.Unregister(writer);
            await coordinator.DisposeAsync();
            LlmCapabilityCacheManager.Clear();
            PluginRuntimeFileLog.FlushForTests();
            PluginRuntimeFileLog.ResetForTests();
            Echoglossian.ConfigDirectory = originalConfigDirectory;
            SqliteConnection.ClearAllPools();
            Directory.Delete(configDir, recursive: true);
        }
    }

    private sealed class InterceptingFactory : IDbContextFactory<EchoglossianDbContext>
    {
        private readonly DbContextOptions<EchoglossianDbContext> options;
        internal InterceptingFactory(string path, DbTransactionInterceptor interceptor)
        {
            this.options = new DbContextOptionsBuilder<EchoglossianDbContext>()
                .UseSqlite($"Data Source={path}")
                .AddInterceptors(interceptor)
                .Options;
        }

        public EchoglossianDbContext CreateDbContext() => new(this.options);
        public Task<EchoglossianDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(this.CreateDbContext());
    }

    private sealed class CommitGateInterceptor : DbTransactionInterceptor
    {
        internal bool Enabled { get; set; }
        internal TaskCompletionSource<bool> CommitEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> ReleaseCommit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!this.Enabled) { return result; }
            this.CommitEntered.TrySetResult(true);
            await this.ReleaseCommit.Task.WaitAsync(cancellationToken);
            return result;
        }
    }

    private HttpClient GetHttpClient<TTranslator>(TTranslator translator)
        where TTranslator : class
    {
        return (HttpClient)typeof(TTranslator)
            .GetField("httpClient", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(translator)!;
    }

    /// <summary>Builds a context whose token budget admits exactly the newest synthetic line.</summary>
    private static DialogueTranslationContext CreateBoundedContext()
    {
        var session = Guid.NewGuid().ToString();
        var ttl = TimeSpan.FromSeconds(30);
        DialogueTranslationSessionStore.BuildContext("Talk", session, "Krile", "DiscardedTurn", 3, ttl);
        DialogueTranslationSessionStore.BuildContext("Talk", session, "Krile", "RecentTurn", 3, ttl);
        return DialogueTranslationSessionStore.BuildContext(
            "Talk", session, "Krile", "Stay close.", 3, ttl, 20, CancellationToken.None,
            interlocutorHints: new DialogueInterlocutorHints(null, "female", null, null, null, null, null));
    }

    private sealed class StructuredDialogueResponseHandler : HttpMessageHandler
    {
        private const string DefaultResponseBody = """
            {"id":"test","model":"test-model","created":1,"object":"chat.completion","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"{\"text_translated\":\"Fique perto.\"}"}}]}
            """;

        private readonly Func<bool>? isStructuredStartLogged;
        private readonly string responseBody;

        public StructuredDialogueResponseHandler(
            string? responseBody = null,
            Func<bool>? isStructuredStartLogged = null)
        {
            this.responseBody = responseBody ?? DefaultResponseBody;
            this.isStructuredStartLogged = isStructuredStartLogged;
        }

        public string RequestBody { get; private set; } = string.Empty;

        public string? RequestUri { get; private set; }

        public HttpMethod? RequestMethod { get; private set; }

        public bool StructuredStartWasLoggedAtDispatch { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            this.RequestMethod = request.Method;
            this.RequestUri = request.RequestUri?.ToString();
            this.RequestBody = request.Content?.ReadAsStringAsync(cancellationToken)
                .GetAwaiter()
                .GetResult() ?? string.Empty;
            this.StructuredStartWasLoggedAtDispatch = this.isStructuredStartLogged?.Invoke() ?? false;

            return Task.FromResult(
                new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(this.responseBody),
                });
        }
    }

    /// <summary>
    ///     Locates the repository root for production wiring contract checks.
    /// </summary>
    /// <returns>The repository root directory.</returns>
    private static DirectoryInfo FindRepositoryRoot()
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Echoglossian.slnx")))
            {
                return current;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate repository root.");
    }
}

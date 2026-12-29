// <copyright file="LlmCapabilityPolicyServiceTests.NativeEffort.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using System.Text;

using Echoglossian.EFCoreSqlite;
using Echoglossian.PluginUI.Components;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Claude;
using Echoglossian.Translators.Gemini;

using FluentAssertions;

using Newtonsoft.Json.Linq;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>Exercises Gemini and Claude effort using the official SDK serializers and simulated transports.</summary>
public sealed partial class LlmCapabilityPolicyServiceTests
{
    /// <summary>New model IDs remain selectable offline without displacing earlier choices or changing defaults.</summary>
    [Fact]
    public void NativeEffort_OfflineModelsPreserveExistingSelectionsAndOrder()
    {
        var gemini = GeminiTextModelDefaults.PredefinedModels;
        var claude = ClaudeTextModelDefaults.PredefinedModels;
        var config = new Config();
        Assert.Equal("gemini-2.5-flash", Assert.Single(gemini, model => model.IsDefault).Id);
        Assert.Equal("claude-sonnet-4-20250514", Assert.Single(claude, model => model.IsDefault).Id);
        Assert.Equal(0, ModelDropdownUI.ResolveSelection(gemini, config.GeminiModelId).Index);
        Assert.Equal(0, ModelDropdownUI.ResolveSelection(claude, config.ClaudeModel).Index);
        Assert.Equal(new[] { "gemini-2.5-flash", "gemini-2.5-flash-lite", "gemini-2.5-pro" },
            gemini.Take(3).Select(model => model.Id));
        Assert.Equal(new[] { "claude-sonnet-4-20250514", "claude-3-7-sonnet-latest", "claude-3-5-haiku-latest", "claude-opus-4-1-20250805" },
            claude.Take(4).Select(model => model.Id));
        foreach (var id in new[] { "gemini-3.1-pro-preview", "gemini-3.1-flash-lite", "gemini-3-flash-preview",
                     "claude-sonnet-4-6", "claude-opus-4-6", "claude-opus-4-7", "claude-opus-4-8" })
        {
            var models = id.StartsWith("gemini-", StringComparison.Ordinal) ? gemini : claude;
            Assert.True(Assert.Single(models, model => model.Id == id).SupportsText);
            Assert.Equal(id, models[ModelDropdownUI.ResolveSelection(models, id).Index].Id);
        }
    }

    /// <summary>Checks native effort fields on both SDK paths, including explicit provider defaults.</summary>
    [Theory]
    [InlineData("gemini-3.1-pro-preview", "medium", "MEDIUM")]
    [InlineData("gemini-3.1-flash-lite", "minimal", "MINIMAL")]
    [InlineData("gemini-3-flash-preview", "low", "LOW")]
    [InlineData("gemini-3-flash-preview", null, null)]
    [InlineData("gemini-3.1-pro-preview", "minimal", null)]
    [InlineData("claude-opus-4-6", "low", "low")]
    [InlineData("claude-sonnet-4-6", "max", "max")]
    [InlineData("claude-opus-4-7", "xhigh", "xhigh")]
    [InlineData("claude-opus-4-8", "high", "high")]
    [InlineData("claude-opus-4-8", null, null)]
    [InlineData("claude-sonnet-4-6", "xhigh", null)]
    public async Task NativeEffort_SendsOnlySupportedLevelsOnPlainAndStructuredRequests(
        string model, string? selected, string? expected)
    {
        var scope = NativeEffortScope(model);
        var gemini = scope.Engine == Echoglossian.TransEngines.Gemini;
        foreach (var structured in new[] { false, true })
        {
            using var handler = new NativeEffortHandler(NativeEffortResponse(gemini, structured));
            using var http = new HttpClient(handler);
            var translator = CreateNativeEffortTranslator(scope, selected, new CapturingPluginLog(), http);
            var translated = structured
                ? await ((IDialogueContextAwareTranslator)translator).TranslateAsync(
                    "Stay.", "en", "pt", CreateBoundedContext() with { Mode = StructuredDialogueMode.Structured })
                : await translator.TranslateAsync("Stay.", "en", "pt");

            translated.Should().Be("Fique.");
            handler.Requests.Count.Should().Be(1);
            var request = handler.Requests[^1];
            request["reasoning_effort"].Should().BeNull();
            if (gemini)
            {
                handler.RequestUri.Should().EndWith($"/v1beta/models/{model}:generateContent");
                var generation = request["generationConfig"];
                var thinking = generation?["thinkingConfig"];
                (thinking != null).Should().Be(expected != null);
                ((string?)thinking?["thinkingLevel"]).Should().Be(expected);
                (thinking?["thinkingBudget"]).Should().BeNull();
                (generation?["responseJsonSchema"] != null).Should().Be(structured);
            }
            else
            {
                handler.RequestUri.Should().Be("https://api.anthropic.com/v1/messages");
                ((string?)request["model"]).Should().Be(model);
                (request["output_config"] != null).Should().Be(expected != null);
                ((string?)request["output_config"]?["effort"]).Should().Be(expected);
                request["thinking"].Should().BeNull();
                ((string?)request["tool_choice"]?["type"]).Should().Be(structured ? "tool" : null);
            }
        }
    }

    /// <summary>A model rejection changes subsequent requests on the same instance without echoing the response.</summary>
    [Theory]
    [InlineData("gemini-3.1-pro-preview")]
    [InlineData("claude-opus-4-7")]
    public async Task NativeEffort_Rejected400SuppressesTheNextRequestParameterWithoutLeakingPayload(string model)
    {
        await this.WithTemporaryConfigurationDirectoryAsync(async directory =>
        {
            var scope = NativeEffortScope(model);
            var gemini = scope.Engine == Echoglossian.TransEngines.Gemini;
            var log = new CapturingPluginLog();
            using var handler = new NativeEffortHandler(NativeEffortResponse(gemini, false))
            {
                FirstBadRequest = gemini
                    ? """{"error":{"code":400,"message":"thinkingLevel is not supported. private-response","status":"INVALID_ARGUMENT"}}"""
                    : """{"type":"error","error":{"type":"invalid_request_error","message":"output_config.effort is not supported. private-response"}}""",
            };
            using var http = new HttpClient(handler);
            var translator = CreateNativeEffortTranslator(scope, "low", log, http);
            var first = await ((IDialogueContextAwareTranslator)translator).TranslateAsync(
                "Stay.", "en", "pt", CreateBoundedContext());

            first.Should().Contain("HTTP 400").And.NotContain("private-response");
            handler.Requests.Count.Should().Be(1);
            var field = gemini ? "generationConfig.thinkingConfig.thinkingLevel" : "output_config.effort";
            ((string?)handler.Requests[^1].SelectToken(field)).Should().Be(gemini ? "LOW" : "low");
            LlmCapabilityPolicyService.GetSnapshot(scope).GetDecision(LlmCapabilityParameterName.ReasoningEffort)
                .SupportState.Should().Be(LlmCapabilitySupportState.Unsupported);
            var second = await translator.TranslateAsync("Stay.", "en", "pt");
            second.Should().Be("Fique.");
            handler.Requests.Count.Should().Be(2);
            handler.Requests[^1].SelectToken(field).Should().BeNull();
            log.DebugMessages.Concat(log.ErrorMessages).Concat(log.WarningMessages)
                .Should().OnlyContain(message => !message.Contains("private-response", StringComparison.Ordinal));
            using var database = new EchoglossianDbContext(directory);
            database.LlmModelCapabilityObservations.Should().ContainSingle(observation =>
                observation.ModelId == model && observation.ParameterName == nameof(LlmCapabilityParameterName.ReasoningEffort) &&
                !observation.MessageExcerpt.Contains("private-response"));
        });
    }

    /// <summary>Builds the exact public endpoint scope for a native SDK test.</summary>
    private static LlmCapabilityScope NativeEffortScope(string model)
    {
        return model.StartsWith("gemini-", StringComparison.Ordinal)
            ? new(Echoglossian.TransEngines.Gemini, "Gemini", "https://generativelanguage.googleapis.com", model)
            : new(Echoglossian.TransEngines.Claude, "Anthropic", "https://api.anthropic.com", model);
    }

    /// <summary>Captures the selected level when the translator is created, before pending edits.</summary>
    private static ITranslator CreateNativeEffortTranslator(
        LlmCapabilityScope scope, string? selected, CapturingPluginLog log, HttpClient transport)
    {
        var config = new Config
        {
            GeminiTranslatorApiKey = new string('k', 25),
            GeminiModel = scope.ModelId,
            ClaudeApiKey = "synthetic",
            ClaudeBaseUrl = scope.EndpointScope,
            ClaudeModel = scope.ModelId,
        };
        config.SetReasoningEffort(scope, selected);
        ITranslator translator = scope.Engine == Echoglossian.TransEngines.Gemini
            ? new GeminiTranslator(log, config, new Google.GenAI.Types.ClientOptions { HttpClientFactory = () => transport })
            : new ClaudeTranslator(log, config, transport);
        config.SetReasoningEffort(scope, null);
        return translator;
    }

    /// <summary>Supplies one valid native SDK result for the selected transport and request format.</summary>
    private static string NativeEffortResponse(bool gemini, bool structured)
    {
        return (gemini, structured) switch
        {
            (true, false) => """{"candidates":[{"content":{"parts":[{"text":"Fique."}]}}]}""",
            (true, true) => """{"candidates":[{"content":{"parts":[{"text":"{\"speaker_translated\":\"\",\"text_translated\":\"Fique.\"}"}]}}]}""",
            (false, false) => """{"id":"msg_test","type":"message","role":"assistant","model":"test","usage":{"input_tokens":4,"output_tokens":2},"stop_reason":"end_turn","stop_sequence":null,"content":[{"type":"text","text":"Fique."}]}""",
            (false, true) => """{"id":"msg_test","type":"message","role":"assistant","model":"test","usage":{"input_tokens":4,"output_tokens":2},"stop_reason":"tool_use","stop_sequence":null,"content":[{"type":"tool_use","id":"toolu_test","name":"submit_dialogue_translation","input":{"speaker_translated":"","text_translated":"Fique."}}]}""",
        };
    }

    /// <summary>Records outbound SDK requests and can reject the first one before returning a translation.</summary>
    private sealed class NativeEffortHandler(string response) : HttpMessageHandler
    {
        /// <summary>Gets an optional 400 reply for the first dispatch only.</summary>
        internal string? FirstBadRequest { get; init; }

        /// <summary>Gets the serialized payloads in dispatch order.</summary>
        internal List<JObject> Requests { get; } = [];

        /// <summary>Gets the last endpoint used by the SDK.</summary>
        internal string? RequestUri { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.RequestUri = request.RequestUri?.ToString();
            this.Requests.Add(JObject.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)));
            var rejection = this.Requests.Count == 1 ? this.FirstBadRequest : null;
            return new HttpResponseMessage(rejection == null ? HttpStatusCode.OK : HttpStatusCode.BadRequest)
            {
                Content = new StringContent(rejection ?? response, Encoding.UTF8, "application/json"),
            };
        }
    }
}

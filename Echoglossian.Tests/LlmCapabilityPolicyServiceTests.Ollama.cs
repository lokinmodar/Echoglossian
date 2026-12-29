// <copyright file="LlmCapabilityPolicyServiceTests.Ollama.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Ollama;
using Newtonsoft.Json.Linq;
using Xunit;
using static Echoglossian.Tests.OllamaTransportTests;

namespace Echoglossian.Tests;

/// <summary>Verifies Ollama model feedback on its OpenAI-compatible and native endpoints.</summary>
public sealed partial class LlmCapabilityPolicyServiceTests
{
    /// <summary>One explicit rejection disables the option on subsequent calls without dropping the saved preference.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OllamaEffort_ExplicitRejectionSuppressesOnlyTheRejectedModel(bool native)
    {
        const string endpoint = "http://ollama.example";
        const string model = "sample:7b";
        var scope = new LlmCapabilityScope(Echoglossian.TransEngines.Ollama, "Ollama", endpoint, model);
        using var metadata = new HttpClient(new RecordingHandler(_ => Reply(200, """{"thinking":{"values":["low"]}}""")));
        try
        {
            await this.WithTemporaryConfigurationDirectoryAsync(async _ =>
            {
                await OllamaModelManager.RefreshSelectedModelAsync(endpoint, model, CancellationToken.None, metadata);
                var config = new Config { UseLiveOllamaModelList = true, OllamaUrl = endpoint, OllamaModel = model };
                config.SetReasoningEffort(scope, "low");
                var attempts = 0;
                using var handler = new RecordingHandler(request =>
                {
                    if (native && request.RequestUri!.AbsolutePath == "/v1/chat/completions")
                    {
                        return Reply(404, "404 page not found");
                    }

                    if (++attempts == 1)
                    {
                        return Reply(400, native
                            ? """{"error":"think is not supported. private-response"}"""
                            : """{"error":{"message":"reasoning_effort is not supported. private-response"}}""");
                    }

                    return Reply(200, native
                        ? """{"response":"Fique."}"""
                        : """{"id":"test","model":"test","created":1,"object":"chat.completion","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"Fique."}}]}""");
                });
                using var transport = new HttpClient(handler);
                var log = new CapturingPluginLog();
                var translator = new OllamaTranslator(log, config, transport);

                var rejected = await translator.TranslateAsync("Stay.", "en", "pt");
                Assert.Contains("HTTP 400", rejected);
                Assert.DoesNotContain("private-response", rejected);
                Assert.Equal(native ? 2 : 1, handler.Bodies.Count);
                var parameter = native ? "think" : "reasoning_effort";
                Assert.Equal("low", (string?)JObject.Parse(handler.Bodies[^1])[parameter]);
                Assert.Equal(LlmCapabilitySupportState.Unsupported, LlmCapabilityPolicyService.GetSnapshot(scope)
                    .GetDecision(LlmCapabilityParameterName.ReasoningEffort).SupportState);
                Assert.NotEqual(LlmCapabilitySupportState.Unsupported, LlmCapabilityPolicyService.GetSnapshot(scope with { ModelId = "other" })
                    .GetDecision(LlmCapabilityParameterName.ReasoningEffort).SupportState);
                Assert.Equal("Fique.", await translator.TranslateAsync("Stay here.", "en", "pt"));
                Assert.Equal(2, attempts);
                Assert.False(JObject.Parse(handler.Bodies[^1]).ContainsKey(parameter));
                Assert.Equal("low", Assert.Single(config.ReasoningEffortByModel).Value);
                Assert.All(log.DebugMessages.Concat(log.ErrorMessages).Concat(log.WarningMessages),
                    message => Assert.DoesNotContain("private-response", message));
            });
        }
        finally
        {
            OllamaModelManager.ResetToDefault();
        }
    }
}

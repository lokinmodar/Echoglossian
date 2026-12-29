// <copyright file="StructuredDialogueDiagnosticsHelperTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Translators;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Helpers;
using Echoglossian.Tests.TestDoubles;
using FluentAssertions;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers the shared structured dialogue diagnostics formatting helper.
/// </summary>
public class StructuredDialogueDiagnosticsHelperTests
{
    /// <summary>
    ///     Ensures request diagnostics identify the effective route, glossary
    ///     state, and capability decisions.
    /// </summary>
    [Fact]
    public void FormatStructuredStartMessage_ShouldIncludeRouteGlossaryAndCapabilityDecisionTokens()
    {
        var scope = new LlmCapabilityScope(
            Echoglossian.TransEngines.ChatGPT,
            "OpenAI",
            "https://api.openai.com/v1",
            "gpt-5.6-terra");

        string message = StructuredDialogueDiagnosticsHelper.FormatStructuredStartMessage(
            scope,
            "chat/completions",
            StructuredDialogueProviderCapability.JsonSchema,
            "Talk",
            1,
            2,
            true,
            false,
            420,
            640,
            "Return only a JSON object...",
            "All these bright lights...",
            [
                "temperature=omitted(default-only)",
                "reasoning_effort=explicit-none(unsupported)",
            ]);

        message.Should().Contain("structured-start");
        message.Should().Contain("endpointScope=https://api.openai.com/v1");
        message.Should().Contain("route=chat-completions");
        message.Should().Contain("glossaryCount=2");
        message.Should().Contain("requestPromptLength=420").And.Contain("requestJsonLength=640");
        message.Should().Contain("promptPreview=[redacted]").And.Contain("sourcePreview=[redacted]");
        message.Should().NotContain("Return only").And.NotContain("bright lights");
        message.Should().Contain("capabilityDecisions=temperature=omitted(default-only)|reasoning_effort=explicit-none(unsupported)");
    }

    /// <summary>
    ///     Ensures response diagnostics retain lengths without exposing the payload or translation.
    /// </summary>
    [Fact]
    public void FormatStructuredSuccessMessage_ShouldKeepLengthsWithoutResponseContent()
    {
        var scope = new LlmCapabilityScope(
            Echoglossian.TransEngines.OpenRouter,
            "OpenRouter",
            "https://openrouter.ai/api/v1",
            "openai/gpt-5-mini");

        string message = StructuredDialogueDiagnosticsHelper.FormatStructuredSuccessMessage(
            scope,
            "chat/completions",
            StructuredDialogueProviderCapability.JsonSchema,
            true,
            218,
            84,
            "{\"textTranslated\":\"sk-secret should never leak\"}",
            "Texto traduzido final");

        message.Should().Contain("structured-success");
        message.Should().Contain("glossaryApplied=true");
        message.Should().Contain("rawPayloadLength=218");
        message.Should().Contain("translatedLength=84");
        message.Should().Contain("model=openai/gpt-5-mini");
        message.Should().Contain("rawPayloadPreview=[redacted]").And.Contain("translatedPreview=[redacted]");
        message.Should().NotContain("sk-secret").And.NotContain("textTranslated").And.NotContain("Texto traduzido");
    }

    /// <summary>
    ///     Ensures both header-style and JSON-style bearer credentials are
    ///     redacted before a structured response preview is logged.
    /// </summary>
    [Fact]
    public void FormatStructuredSuccessMessage_ShouldRedactBearerCredentials()
    {
        var scope = new LlmCapabilityScope(
            Echoglossian.TransEngines.ChatGPT,
            "OpenAI",
            "https://api.openai.com/v1",
            "gpt-5.6-terra");

        string message = StructuredDialogueDiagnosticsHelper.FormatStructuredSuccessMessage(
            scope,
            "chat/completions",
            StructuredDialogueProviderCapability.JsonSchema,
            false,
            64,
            8,
            "Authorization: Bearer abc123; {\"authorization\":\"Bearer xyz456\"}",
            "Traducao");

        message.Should().Contain("[redacted]");
        message.Should().NotContain("abc123");
        message.Should().NotContain("xyz456");
    }

    /// <summary>
    ///     Ensures private hosts, paths, user information and query strings never reach diagnostics.
    /// </summary>
    [Theory]
    [InlineData(@"https://user:password@api.openai.com/v1?api_key=secret#fragment\r\nforged=true")]
    [InlineData("http://private-machine:11434")]
    [InlineData("https://api.openai.com/v1/private-tenant")]
    [InlineData("https://api.openai.com/v1?key=private-key")]
    [InlineData("https://api.openai.com.private-tenant.example/v1")]
    public void StructuredMessages_ShouldRedactNonstandardEndpoints(string endpoint)
    {
        var scope = new LlmCapabilityScope(
            Echoglossian.TransEngines.ChatGPT,
            "OpenAI",
            endpoint.Replace(@"\r\n", "\r\n", StringComparison.Ordinal),
            "gpt-5.6-terra");

        string startMessage = StructuredDialogueDiagnosticsHelper.FormatStructuredStartMessage(
            scope,
            "chat/completions",
            StructuredDialogueProviderCapability.JsonSchema,
            "Talk",
            0,
            0,
            false,
            false,
            24,
            null,
            "Prompt",
            "Source",
            []);
        string fallbackMessage = StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
            "OpenAI",
            "gpt-5.6-terra",
            StructuredDialogueProviderCapability.JsonSchema,
            "request",
            "bad-request",
            endpointScope: scope.EndpointScope);

        var successMessage = StructuredDialogueDiagnosticsHelper.FormatStructuredSuccessMessage(
            scope, "chat/completions", StructuredDialogueProviderCapability.JsonSchema, false, 16, 7,
            "Private payload", "Private translation");
        foreach (var message in new[] { startMessage, fallbackMessage, successMessage })
        {
            message.Should().Contain("endpointScope=[redacted]").And.NotContain("://");
            message.Should().NotContain("user").And.NotContain("password").And.NotContain("secret");
            message.Should().NotContain("private").And.NotContain("forged");
            message.Should().NotContain("\r").And.NotContain("\n");
        }
    }

    /// <summary>Untrusted catalog identifiers must not leak through the model field or the Gemini route.</summary>
    [Theory]
    [InlineData("https://private.example")]
    [InlineData("model?key=private")]
    [InlineData("sk-private")]
    [InlineData("AIzaPrivate")]
    public void FormatStructuredSuccessMessage_UnsafeModelAndRoute_AreRedacted(string model)
    {
        var scope = new LlmCapabilityScope(
            Echoglossian.TransEngines.Gemini, "Gemini", "https://generativelanguage.googleapis.com", model);
        var message = StructuredDialogueDiagnosticsHelper.FormatStructuredSuccessMessage(
            scope, $"v1beta/models/{model}:generateContent", StructuredDialogueProviderCapability.JsonSchema,
            false, 20, 2, "Payload", "Ok");

        message.Should().Contain("model=[redacted]").And.Contain("route=[redacted]");
        message.Should().NotContain("private");
    }

    /// <summary>
    ///     Ensures captured debug logs render their structured values for
    ///     complete assertions in later provider tests.
    /// </summary>
    [Fact]
    public void CapturingPluginLog_Debug_ShouldRenderMessageValues()
    {
        var pluginLog = new CapturingPluginLog();

        pluginLog.Debug(
            "route={Route}, status={Status}",
            "chat/completions",
            200);

        pluginLog.DebugMessages.Should().ContainSingle()
            .Which.Should().Be("route=\"chat/completions\", status=200");
    }

    /// <summary>
    ///     Ensures structured fallback diagnostics expose a normalized shape
    ///     with provider, model, capability, stage, and HTTP status.
    /// </summary>
    [Fact]
    public void FormatStructuredFallbackMessage_ShouldIncludeNormalizedShape()
    {
        string message = StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
            "Gemini",
            "gemini-2.5-flash",
            StructuredDialogueProviderCapability.JsonSchema,
            "exception",
            "Bad Request",
            400);

        message.Should().Contain("provider=Gemini");
        message.Should().Contain("model=gemini-2.5-flash");
        message.Should().Contain("capability=json-schema");
        message.Should().Contain("stage=exception");
        message.Should().Contain("reason=provider-exception");
        message.Should().Contain("status=400");
    }

    /// <summary>
    ///     Ensures non-exception fallback reasons redact quoted JSON
    ///     credentials before token normalization reaches the diagnostic log.
    /// </summary>
    [Fact]
    public void FormatStructuredFallbackMessage_ShouldRedactQuotedJsonSecretInNonExceptionReason()
    {
        string message = StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
            "Gemini",
            "gemini-2.5-flash",
            StructuredDialogueProviderCapability.JsonSchema,
            "validation",
            "Provider rejected password=correct-horse and {\"apiKey\":\"plain-secret\"} at ?key=gemini-secret",
            400);

        message.Should().Contain("structured-fallback");
        message.Should().Contain("reason=unknown");
        message.Should().NotContain("provider-rejected");
        message.Should().NotContain("correct-horse");
        message.Should().NotContain("plain-secret");
        message.Should().NotContain("gemini-secret");
    }

    /// <summary>
    ///     Ensures fallback logs keep failure codes but never include rejected content.
    /// </summary>
    [Fact]
    public void FormatStructuredFallbackMessage_ShouldRedactExcerptAndKeepFailureCode()
    {
        string message = StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
            "Gemini",
            "gemini-2.5-flash",
            StructuredDialogueProviderCapability.JsonSchema,
            "validation",
            "invalid-structured-dialogue-json",
            400,
            "Private line. apiKey=sk-secret-1234567890 token=abc123");

        message.Should().Contain("excerpt=[redacted]").And.Contain("reason=invalid-structured-dialogue-json");
        message.Should().NotContain("Private line");
        message.Should().NotContain("sk-secret-1234567890");
        message.Should().NotContain("token=abc123");
        message.Length.Should().BeLessThan(240);
    }

    /// <summary>
    ///     Ensures fallback diagnostics preserve the effective endpoint, route,
    ///     capability decisions, and glossary state.
    /// </summary>
    [Fact]
    public void FormatStructuredFallbackMessage_ShouldIncludeEffectiveRequestShape()
    {
        string message = StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
            "OpenAI",
            "gpt-5.6-terra",
            StructuredDialogueProviderCapability.JsonSchema,
            "request",
            "unsupported-parameter",
            400,
            endpointScope: "https://api.openai.com/v1",
            route: "chat/completions",
            capabilityDecisionTokens: ["reasoning_effort=explicit-none(unsupported)"],
            glossaryApplied: true);

        message.Should().Contain("endpointScope=https://api.openai.com/v1");
        message.Should().Contain("route=chat-completions");
        message.Should().Contain("capabilityDecisions=reasoning_effort=explicit-none(unsupported)");
        message.Should().Contain("glossaryApplied=true");
    }
}

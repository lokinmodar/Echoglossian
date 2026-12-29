// <copyright file="DeepSeekRequestFailureTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using System.Text.Json;

using Echoglossian.Properties;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Checks DeepSeek errors at the boundary between the adapter and the game.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class DeepSeekRequestFailureTests
{
    /// <summary>Rejects incomplete settings locally and distinguishes a bad endpoint from a missing key.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidConfiguration_KeepsSourceWithoutDispatching(bool missingKey)
    {
        var handler = new FailOnceHandler(HttpStatusCode.Unauthorized);
        using var transport = new HttpClient(handler);
        var log = new CapturingPluginLog();
        var translator = new DeepSeekTranslator(log, new Config
        {
            DeepSeekTranslatorApiKey = missingKey ? "  " : "synthetic",
            DeepSeekBaseUrl = missingKey ? "https://example.invalid/v1" : "bad endpoint",
        }, transport);
        TranslationFailureClassification? reported = null;
        var service = new TranslationService(static text => text, translator, (int)Echoglossian.TransEngines.DeepSeek,
            reportTranslationFailure: (_, failure) => reported = failure);

        Assert.Equal("Find the guide.", await service.TranslateAsync("Find the guide.", "en", "pt"));
        Assert.Empty(handler.Authorizations);
        Assert.NotNull(reported);
        Assert.Equal(TranslationFailureKind.EngineUnavailable, reported.Kind);
        Assert.Equal(missingKey
            ? Resources.DeepSeekTranslationUnavailablePleaseCheckYourAPIKey
            : Resources.OpenAiCompatibleTranslationUnavailablePleaseCheckProviderConfiguration, reported.UserFacingMessage);
    }

    /// <summary>Redacts provider errors and retries the same input only when the caller requests it again.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "llm-authentication-failure", false)]
    [InlineData(HttpStatusCode.Unauthorized, "llm-authentication-failure", true)]
    [InlineData(HttpStatusCode.PaymentRequired, "llm-quota-or-rate-limit", false)]
    [InlineData(HttpStatusCode.TooManyRequests, "llm-quota-or-rate-limit", true)]
    [InlineData(HttpStatusCode.RequestTimeout, "llm-timeout", false)]
    [InlineData(HttpStatusCode.GatewayTimeout, "llm-timeout", true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "llm-endpoint-unavailable", true)]
    public async Task ProviderError_ReportsOnlyStatusAndCachesOnlyRecovery(HttpStatusCode status, string reason, bool dialogue)
    {
        var handler = new FailOnceHandler(status);
        using var transport = new HttpClient(handler);
        var log = new CapturingPluginLog();
        var translator = new DeepSeekTranslator(log, new Config
        {
            DeepSeekTranslatorApiKey = "  synthetic  ",
            DeepSeekBaseUrl = " https://example.invalid/v1 ",
            DeepSeekModel = "example",
        }, transport);
        TranslationFailureClassification? reported = null;
        string? transientReason = null;
        string? persistedReason = null;
        var service = new TranslationService(static text => text, translator, (int)Echoglossian.TransEngines.DeepSeek,
            recordFailedTranslation: (_, _, _, _, failure, _) => persistedReason = failure,
            recordTransientFailedTranslation: (_, _, _, _, failure, _) => transientReason = failure,
            reportTranslationFailure: (_, failure) => reported = failure);
        DialogueTranslationContext? context = dialogue ? new DialogueTranslationContext("Talk", "session", "Guide", []) : null;

        Assert.Equal("Stay.", await service.TranslateAsync("Stay.", "en", "pt", context));
        Assert.Equal("Bearer synthetic", Assert.Single(handler.Authorizations));
        Assert.NotNull(reported);
        Assert.Equal(reason, reported.FailureReason);
        Assert.Equal($"{Resources.TranslationError} HTTP {(int)status}", reported.UserFacingMessage);
        Assert.Equal(reason, transientReason);
        Assert.Null(persistedReason);
        Assert.Equal($"DeepSeek translation failed (HTTP {(int)status}).", Assert.Single(log.ErrorMessages));

        Assert.Equal("Fique.", await service.TranslateAsync("Stay.", "en", "pt", context));
        Assert.Equal("Fique.", await service.TranslateAsync("Stay.", "en", "pt", context));
        Assert.Equal(2, handler.Authorizations.Count);
    }

    /// <summary>Preserves an HTTP fallback's authentication status after structured format rejection.</summary>
    [Fact]
    public async Task RejectedFormat_ReportsFallbackAuthenticationFailureWithoutRetry()
    {
        var handler = new FailOnceHandler(HttpStatusCode.Unauthorized, rejectFormat: true);
        using var transport = new HttpClient(handler);
        var log = new CapturingPluginLog();
        var translator = new DeepSeekTranslator(log, new Config
        {
            DeepSeekTranslatorApiKey = "synthetic",
            DeepSeekBaseUrl = "https://example.invalid/v1",
            DeepSeekModel = "example",
        }, transport);
        var context = new DialogueTranslationContext("Talk", "session", "Guide", []);

        var result = await translator.TranslateAsync("Stay.", "en", "pt", context);

        Assert.Equal(2, handler.Authorizations.Count);
        Assert.All(handler.Authorizations, value => Assert.Equal("Bearer synthetic", value));
        Assert.Equal($"[{Resources.TranslationError} HTTP 401]", result);
        Assert.False(TranslationResultGuard.IsPersistableTranslation(result));
        Assert.Equal("DeepSeek translation failed (HTTP 401).", Assert.Single(log.ErrorMessages));
        Assert.DoesNotContain(log.DebugMessages, message => message.Contains("synthetic", StringComparison.Ordinal));
    }

    /// <summary>Optionally rejects the format, echoes a fictitious secret once, then serves valid output.</summary>
    private sealed class FailOnceHandler(HttpStatusCode status, bool rejectFormat = false) : HttpMessageHandler
    {
        /// <summary>Gets the credentials sent with each request to the simulated transport.</summary>
        internal List<string?> Authorizations { get; } = [];

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.Authorizations.Add(request.Headers.Authorization?.ToString());
            if (rejectFormat && this.Authorizations.Count == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":{"message":"unsupported response_format"}}"""),
                };
            }

            if (this.Authorizations.Count == (rejectFormat ? 2 : 1))
            {
                return new HttpResponseMessage(status)
                {
                    Content = new StringContent("""{"error":{"message":"private response containing Bearer synthetic"}}"""),
                };
            }

            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var content = body.RootElement.TryGetProperty("response_format", out _)
                ? """{"speaker_translated":"Guia","text_translated":"Fique."}"""
                : "Fique.";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    id = "example",
                    @object = "chat.completion",
                    created = 1,
                    model = "example",
                    choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content } } },
                })),
            };
        }
    }
}

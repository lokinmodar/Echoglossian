// <copyright file="CompatibleChatRecoveryTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using System.Text.Json;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Exercises SDK requests and the HTTP recovery path through the public translation entry point.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class CompatibleChatRecoveryTests
{
    /// <summary>Reuses a known format rejection for this adapter and sends the configured key only when enabled.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedFormat_UsesPlainHttpForThisModel(bool useAuth)
    {
        var handler = new ScriptedServer(HttpStatusCode.BadRequest, "unsupported response_format");
        using var transport = new HttpClient(handler);
        var translator = new LmStudioTranslator(new NoOpPluginLog(), new Config
        {
            LmStudioBaseUrl = "http://localhost:1234/proxy/v1",
            LmStudioModel = "example",
            UseLmStudioAuth = useAuth,
            LmStudioApiKey = "synthetic",
        }, transport);
        var context = new DialogueTranslationContext("Talk", "session", "Guide", []);
        Assert.Equal("Bom dia.", await translator.TranslateAsync("Good morning.", "en", "pt", context));
        Assert.Equal("Bom dia.", await translator.TranslateAsync("Morning!", "en", "pt", context));
        Assert.Equal(new[] { true, false, false }, handler.Structured);
        Assert.All(handler.Auth, value => Assert.Equal(useAuth ? "Bearer synthetic" : null, value));
    }

    /// <summary>A terminal provider error does not generate a second translation.</summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task TerminalFailure_DispatchesOnce(HttpStatusCode status)
    {
        var handler = new ScriptedServer(status, "invalid model");
        using var transport = new HttpClient(handler);
        var translator = new LmStudioTranslator(new NoOpPluginLog(), new Config
        {
            LmStudioBaseUrl = "http://localhost:1234/proxy/v1",
            LmStudioModel = "example",
        }, transport);
        var result = await translator.TranslateAsync("Hello.", "en", "pt", new DialogueTranslationContext("Talk", "session", "Guide", []));
        Assert.False(TranslationResultGuard.IsPersistableTranslation(result));
        Assert.Equal(new[] { true }, handler.Structured);
    }

    /// <summary>Refuses the first completion and then returns a plain completion from the same endpoint.</summary>
    private sealed class ScriptedServer(HttpStatusCode status, string failure) : HttpMessageHandler
    {
        internal List<bool> Structured { get; } = [];
        internal List<string?> Auth { get; } = [];

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/proxy/v1/chat/completions", request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            this.Structured.Add(body.RootElement.TryGetProperty("response_format", out _));
            this.Auth.Add(request.Headers.Authorization?.ToString());
            return this.Structured.Count == 1
                ? new HttpResponseMessage(status) { Content = new StringContent(JsonSerializer.Serialize(new { error = new { message = failure } })) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"choices":[{"message":{"content":"Bom dia."}}]}""") };
        }
    }
}

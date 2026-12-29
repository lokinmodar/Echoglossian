// <copyright file="DeepLTransportTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using System.Web;
using Dalamud.Game;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Verifies native client languages on both DeepL request formats without a network connection.</summary>
public sealed class DeepLTransportTests
{
    /// <summary>Checks the actual source and target sent by the SDK and the keyless client.</summary>
    [Theory]
    [InlineData(ClientLanguage.Japanese, "JA")]
    [InlineData(ClientLanguage.English, "EN")]
    [InlineData(ClientLanguage.German, "DE")]
    [InlineData(ClientLanguage.French, "FR")]
    public async Task TranslateAsync_NativeClientLanguage_SendsExpectedDeepLCodes(ClientLanguage language, string expected)
    {
        Assert.True(RuntimeLanguageHelper.TryResolveSourceLanguage(language, out var source));

        foreach (var useKey in new[] { true, false })
        {
            var handler = new DeepLResponseHandler(HttpStatusCode.OK);
            using var http = new HttpClient(handler);
            ITranslator translator = new DeepLTranslator(new NoOpPluginLog(), useKey, "synthetic:fx", http);

            var service = new TranslationService(text => text, translator, (int)Echoglossian.TransEngines.Deepl);
            Assert.Equal("Olá", await service.TranslateAsync("Greeting", source, "pt"));
            Assert.Equal(useKey ? expected.ToLowerInvariant() : expected, handler.Source);
            Assert.Equal(useKey ? "pt-BR" : "PT-BR", handler.Target);
            Assert.Equal(useKey ? "api-free.deepl.com" : "www2.deepl.com", handler.Host);
        }
    }

    /// <summary>A keyless HTTP 200 can carry a client update notice repeated in several languages.</summary>
    /// <param name="syncFirst">Whether the synchronous entry point receives the first response.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Translate_KeylessUpdateNotice_RejectsWholeReplyAndDisablesOnlyThisInstance(bool syncFirst)
    {
        var log = new CapturingPluginLog();
        var handler = new DeepLResponseHandler(HttpStatusCode.OK) { Reply = () => Task.FromResult(UpdateNotice()) };
        using var http = new HttpClient(handler);
        ITranslator translator = new DeepLTranslator(log, false, string.Empty, http);

        var first = syncFirst
            ? translator.Translate("Greeting", "en", "pt")
            : await translator.TranslateAsync("Greeting", "en", "pt");
        Assert.Null(first);
        Assert.Null(translator.Translate("Next line", "en", "fr"));
        Assert.Null(await translator.TranslateAsync("Last line", "en", "de"));
        Assert.Equal(1, handler.RequestCount);
        var warning = Assert.Single(log.WarningMessages);
        Assert.Contains("DeepL", warning);
        Assert.DoesNotContain("older version", warning);
        Assert.DoesNotContain("private", warning);
        Assert.DoesNotContain(log.DebugMessages, message => message.Contains("private", StringComparison.Ordinal));
        Assert.Empty(log.ErrorMessages);

        foreach (var useKey in new[] { false, true })
        {
            using var freshHttp = new HttpClient(new DeepLResponseHandler(HttpStatusCode.OK));
            ITranslator fresh = new DeepLTranslator(log, useKey, "synthetic:fx", freshHttp);
            Assert.Equal("Olá", await fresh.TranslateAsync("Greeting", "en", "pt"));
            Assert.Equal("Olá", fresh.Translate("Greeting", "en", "pt"));
        }

        Assert.DoesNotContain(log.DebugMessages, message => message.Contains("Olá", StringComparison.Ordinal));
    }

    /// <summary>A late second notice for the same instance cannot produce another warning.</summary>
    [Fact]
    public async Task TranslateAsync_OverlappingKeylessNotices_WarnsOnlyOnce()
    {
        var log = new CapturingPluginLog();
        var delayed = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = true;
        var handler = new DeepLResponseHandler(HttpStatusCode.OK)
        {
            Reply = () => first ? delayed.Task : Task.FromResult(UpdateNotice()),
        };
        using var http = new HttpClient(handler);
        ITranslator translator = new DeepLTranslator(log, false, string.Empty, http);
        var pending = translator.TranslateAsync("First", "en", "pt");
        first = false;
        var next = await translator.TranslateAsync("Second", "en", "pt");
        delayed.SetResult(UpdateNotice());

        Assert.Null(await pending);
        Assert.Null(next);
        Assert.Equal(2, handler.RequestCount);
        Assert.Single(log.WarningMessages);
    }

    /// <summary>Provider exception details must stay out of logs on both request paths.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Translate_TransportException_LogsOnlySafeDiagnostics(bool useKey)
    {
        var log = new CapturingPluginLog();
        var handler = new DeepLResponseHandler(HttpStatusCode.OK)
        {
            Reply = () => throw new InvalidOperationException("private response"),
        };
        using var http = new HttpClient(handler);
        ITranslator translator = new DeepLTranslator(log, useKey, "synthetic:fx", http);

        Assert.Null(await translator.TranslateAsync("Greeting", "en", "pt"));
        Assert.Null(translator.Translate("Greeting", "en", "pt"));
        Assert.Equal(2, log.ErrorMessages.Count);
        Assert.DoesNotContain(log.ErrorMessages, message => message.Contains("private", StringComparison.Ordinal));
    }

    /// <summary>Builds a successful JSON-RPC envelope with a provider notice and multiple translated lines.</summary>
    private static HttpResponseMessage UpdateNotice() => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            """{"jsonrpc":"2.0","result":{"texts":[{"text":"You're using an older version of DeepL. To continue using the app, please update to the latest version.\n\nOlá, private.\nSegunda linha."}]}}"""),
    };

    /// <summary>Ensures a failed provider request cannot publish its input as a successful translation.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Translate_ProviderFailure_ReturnsNoTranslation(bool useKey)
    {
        var handler = new DeepLResponseHandler(HttpStatusCode.Forbidden);
        using var http = new HttpClient(handler);
        ITranslator translator = new DeepLTranslator(new NoOpPluginLog(), useKey, "synthetic:fx", http);

        Assert.Null(await translator.TranslateAsync("Greeting", "ja", "en"));
        Assert.Null(translator.Translate("Greeting", "ja", "en"));
        Assert.Equal(2, handler.RequestCount);
    }

    /// <summary>Both entry points skip HTTP until the keyless rate limit expires.</summary>
    [Theory]
    [InlineData("12", 12)]
    [InlineData("Thu, 01 Jan 1970 00:02:00 GMT", 120)]
    [InlineData(null, 60)]
    [InlineData("invalid", 60)]
    [InlineData("0", 60)]
    [InlineData("Wed, 31 Dec 1969 23:59:59 GMT", 60)]
    public async Task Translate_KeylessRateLimit_ResumesAtDeadline(string? retryAfter, int seconds)
    {
        var clock = new TestClock();
        var handler = new DeepLResponseHandler(HttpStatusCode.TooManyRequests) { RetryAfter = retryAfter };
        using var http = new HttpClient(handler);
        ITranslator translator = new DeepLTranslator(new NoOpPluginLog(), false, string.Empty, http, clock);

        Assert.Null(await translator.TranslateAsync("Greeting", "en", "ru"));
        Assert.Equal(1, handler.RequestCount);
        handler.Status = HttpStatusCode.OK;
        Assert.Null(translator.Translate("Next line", "en", "ru"));
        clock.Now = DateTimeOffset.UnixEpoch.AddSeconds(seconds).AddTicks(-1);
        Assert.Null(await translator.TranslateAsync("Another line", "en", "pt"));
        Assert.Equal(1, handler.RequestCount);

        clock.Now = clock.Now.AddTicks(1);
        Assert.Equal("Olá", await translator.TranslateAsync("Greeting", "en", "pt"));
        Assert.Equal(2, handler.RequestCount);
    }

    /// <summary>An update notice disables the instance even after an overlapping HTTP 429 expires.</summary>
    [Fact]
    public async Task TranslateAsync_KeylessUpdateDuringCooldown_StaysDisabledAfterDeadline()
    {
        var clock = new TestClock();
        var log = new CapturingPluginLog();
        var delayed = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = true;
        var handler = new DeepLResponseHandler(HttpStatusCode.OK)
        {
            Reply = () => first ? delayed.Task : Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)),
        };
        using var http = new HttpClient(handler);
        ITranslator translator = new DeepLTranslator(log, false, string.Empty, http, clock);

        var pending = translator.TranslateAsync("First", "en", "pt");
        first = false;
        Assert.Null(await translator.TranslateAsync("Second", "en", "pt"));
        Assert.Contains("429", Assert.Single(log.WarningMessages));
        delayed.SetResult(UpdateNotice());
        Assert.Null(await pending);

        clock.Now = clock.Now.AddMinutes(2);
        Assert.Null(translator.Translate("Next", "en", "pt"));
        Assert.Null(await translator.TranslateAsync("Last", "en", "pt"));
        Assert.Equal(2, handler.RequestCount);
        Assert.Equal(2, log.WarningMessages.Count);
        Assert.DoesNotContain(log.WarningMessages, message => message.Contains("private", StringComparison.Ordinal));
        Assert.Empty(log.DebugMessages);
        Assert.Empty(log.ErrorMessages);
    }

    /// <summary>Allows precise checks without sleeping.</summary>
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        /// <inheritdoc/>
        public override DateTimeOffset GetUtcNow() => this.Now;
    }

    /// <summary>Records the language fields serialized by the real clients.</summary>
    private sealed class DeepLResponseHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = status;

        public string? RetryAfter { get; init; }

        public string? Source { get; private set; }

        public string? Target { get; private set; }

        public string? Host { get; private set; }

        public int RequestCount { get; private set; }

        public Func<Task<HttpResponseMessage>>? Reply { get; init; }

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.RequestCount++;
            this.Host = request.RequestUri!.Host;
            if (this.Reply != null)
            {
                return await this.Reply();
            }

            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var keyless = request.RequestUri.AbsolutePath == "/jsonrpc";
            if (request.Content.Headers.ContentType?.MediaType == "application/x-www-form-urlencoded")
            {
                var form = HttpUtility.ParseQueryString(body);
                this.Source = form["source_lang"];
                this.Target = form["target_lang"];
            }
            else
            {
                var json = JObject.Parse(body);
                this.Source = (string?)json.SelectToken(keyless ? "params.lang.source_lang_user_selected" : "source_lang");
                this.Target = (string?)json.SelectToken(keyless ? "params.lang.target_lang" : "target_lang");
            }

            var response = keyless
                ? """{"result":{"texts":[{"text":"Olá"}]}}"""
                : """{"translations":[{"detected_source_language":"JA","text":"Olá"}]}""";
            var message = new HttpResponseMessage(this.Status) { Content = new StringContent(response) };
            if (this.Status == HttpStatusCode.TooManyRequests && this.RetryAfter != null)
            {
                message.Headers.TryAddWithoutValidation("Retry-After", this.RetryAfter);
            }

            return message;
        }
    }
}

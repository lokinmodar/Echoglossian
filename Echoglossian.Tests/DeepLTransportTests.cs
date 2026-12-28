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

    /// <summary>Records the language fields serialized by the real clients.</summary>
    private sealed class DeepLResponseHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public string? Source { get; private set; }

        public string? Target { get; private set; }

        public string? Host { get; private set; }

        public int RequestCount { get; private set; }

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.RequestCount++;
            this.Host = request.RequestUri!.Host;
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
            return new HttpResponseMessage(status) { Content = new StringContent(response) };
        }
    }
}

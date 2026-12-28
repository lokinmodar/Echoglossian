// <copyright file="GenericAddonHandlerHelperTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.Helpers;
using Echoglossian.Translators;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers the shared DB-first payload translation helper used by
///     GameWindow-family addon runtimes.
/// </summary>
public sealed class GenericAddonHandlerHelperTests
{
    /// <summary>
    ///     Ensures one batch response that falls back to the original delimited
    ///     payload does not count as translated coverage and instead falls back
    ///     to per-entry translation.
    /// </summary>
    /// <returns>The asynchronous test task.</returns>
    [Fact]
    public async Task TranslatePayloadAsync_BatchFallbackToOriginal_UsesIndividualEntryFallback()
    {
        var translator = new BatchTranslator();
        var translationService = new TranslationService(text => text, translator);

        var translatedPayload = await GenericAddonHandlerHelper.TranslatePayloadAsync(
            new Dictionary<int, string>
            {
                [3] = "Character",
                [4] = "Duty",
            },
            new Dictionary<int, string>(),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<int, string>
            {
                [3] = "Character",
                [4] = "Duty",
            },
            new Dictionary<int, string>(),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SourceClientLanguage("en", "en"),
            "pt-BR",
            translationService);

        Assert.True(translatedPayload.HasValue);
        Assert.Equal("Personagem", translatedPayload.Value.AtkValues[3]);
        Assert.Equal("Dever", translatedPayload.Value.AtkValues[4]);
        Assert.Equal(
            [
                "a3|Character|a4|Duty",
                "Character",
                "Duty",
            ],
            translator.Requests);
    }

    /// <summary>Only missing, ambiguous or unusable fields need another request.</summary>
    [Theory]
    [InlineData("a3|Herói")]
    [InlineData("a3|Herói|s4| ")]
    [InlineData("a3|Herói|s4|Duty")]
    [InlineData("a3|Herói|s4|Um|s4|Dois")]
    [InlineData("a3|Herói|s04|Outro|t9|Extra")]
    public async Task PartialBatch_RetriesOnlyUnresolvedFields(string response)
    {
        var translator = new BatchTranslator(response);
        var atk = new Dictionary<int, string> { [3] = "Character" };
        var array = new Dictionary<int, string> { [4] = "Duty" };

        var result = await GenericAddonHandlerHelper.TranslatePayloadAsync(
            atk, array, new Dictionary<string, string>(),
            atk, array, new Dictionary<string, string>(),
            new SourceClientLanguage("en", "en"), "pt-BR", new TranslationService(text => text, translator));

        Assert.True(result.HasValue);
        Assert.Equal("Herói", Assert.Single(result.Value.AtkValues).Value);
        Assert.Equal("Dever", result.Value.StringArrayValues[4]);
        Assert.Empty(result.Value.TextNodes);
        Assert.Equal(["a3|Character|s4|Duty", "Duty"], translator.Requests);
    }

    /// <summary>Rejected individual results must not publish a partial payload.</summary>
    [Fact]
    public async Task FailedFallback_RejectsPartialPayload()
    {
        var translator = new BatchTranslator("a3|Herói", string.Empty);
        var atk = new Dictionary<int, string> { [3] = "Character" };
        var nodes = new Dictionary<string, string> { ["5:0"] = "Duty" };

        var result = await GenericAddonHandlerHelper.TranslatePayloadAsync(
            atk, new Dictionary<int, string>(), nodes,
            atk, new Dictionary<int, string>(), nodes,
            new SourceClientLanguage("en", "en"), "pt-BR", new TranslationService(text => text, translator));

        Assert.Null(result);
        Assert.Equal(["a3|Character|t5:0|Duty", "Duty"], translator.Requests);
    }

    /// <summary>Accepted identical labels are useful only alongside a real translation.</summary>
    [Theory]
    [InlineData("Duty", false)]
    [InlineData("Dever", true)]
    public async Task IndividualEcho_RequiresSomeTranslatedContent(string duty, bool expected)
    {
        var translator = new BatchTranslator("a3|Eorzea|a4|Duty", duty);
        var atk = new Dictionary<int, string> { [3] = "Eorzea", [4] = "Duty" };

        var result = await GenericAddonHandlerHelper.TranslatePayloadAsync(
            atk, new Dictionary<int, string>(), new Dictionary<string, string>(),
            atk, new Dictionary<int, string>(), new Dictionary<string, string>(),
            new SourceClientLanguage("en", "en"), "pt-BR", new TranslationService(text => text, translator));

        Assert.Equal(expected, result.HasValue);
        if (result.HasValue)
        {
            Assert.Equal("Eorzea", result.Value.AtkValues[3]);
            Assert.Equal("Dever", result.Value.AtkValues[4]);
        }
    }

    /// <summary>Malformed framing must not turn a truncated value into a translation.</summary>
    [Fact]
    public async Task OddBatch_RetriesTheWholeChunk()
    {
        var translator = new BatchTranslator("a3|Incompleto|resto");
        var atk = new Dictionary<int, string> { [3] = "Character" };

        var result = await GenericAddonHandlerHelper.TranslatePayloadAsync(
            atk, new Dictionary<int, string>(), new Dictionary<string, string>(),
            atk, new Dictionary<int, string>(), new Dictionary<string, string>(),
            new SourceClientLanguage("en", "en"), "pt-BR", new TranslationService(text => text, translator));

        Assert.True(result.HasValue);
        Assert.Equal("Personagem", result.Value.AtkValues[3]);
        Assert.Equal(["a3|Character", "Character"], translator.Requests);
    }

    /// <summary>A chunk cannot supply fields from another chunk or from a literal pipe label.</summary>
    [Fact]
    public async Task ChunkBoundary_IsolatesKeysAndLiteralSeparators()
    {
        var translator = new BatchTranslator("a3|Herói|s4|Intruso|t5:0|Intruso");
        var label = new string('x', 3997);
        var atk = new Dictionary<int, string> { [3] = label };
        var array = new Dictionary<int, string> { [4] = "Duty" };
        var nodes = new Dictionary<string, string> { ["5:0"] = "A|B" };

        var result = await GenericAddonHandlerHelper.TranslatePayloadAsync(
            atk, array, nodes, atk, array, nodes,
            new SourceClientLanguage("en", "en"), "pt-BR", new TranslationService(text => text, translator));

        Assert.True(result.HasValue);
        Assert.Equal("Herói", result.Value.AtkValues[3]);
        Assert.Equal("Dever", result.Value.StringArrayValues[4]);
        Assert.Equal("Um|Dois", result.Value.TextNodes["5:0"]);
        Assert.Equal(["a3|" + label, "s4|Duty", "Duty", "A|B"], translator.Requests);
    }

    /// <summary>Records requests and simulates batch and individual provider responses.</summary>
    private sealed class BatchTranslator(string? response = null, string duty = "Dever") : ITranslator
    {
        /// <summary>
        ///     Gets every translation request received by the translator.
        /// </summary>
        public List<string> Requests { get; } = [];

        /// <inheritdoc />
        public string Translate(
            string text,
            string sourceLanguage,
            string targetLanguage)
        {
            return this.Resolve(text);
        }

        /// <inheritdoc />
        public Task<string?> TranslateAsync(
            string text,
            string sourceLanguage,
            string targetLanguage)
        {
            return Task.FromResult<string?>(this.Resolve(text));
        }

        /// <summary>Returns the configured provider result.</summary>
        private string Resolve(string text)
        {
            this.Requests.Add(text);
            return text switch
            {
                "s4|Duty" => text,
                "A|B" => "Um|Dois",
                var batch when batch.Contains('|') => response ?? batch,
                "Character" => "Personagem",
                "Duty" => duty,
                _ => text,
            };
        }
    }
}

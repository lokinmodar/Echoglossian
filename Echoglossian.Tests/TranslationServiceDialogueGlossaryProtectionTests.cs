// <copyright file="TranslationServiceDialogueGlossaryProtectionTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Translators;

using FluentAssertions;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers deterministic dialogue glossary enforcement in the shared
///     translation-service pipeline.
/// </summary>
public class TranslationServiceDialogueGlossaryProtectionTests
{
    /// <summary>
    ///     Ensures dialogue LLM requests protect glossary terms before the
    ///     provider call and restore the configured targets after the provider
    ///     returns the marker-bearing payload unchanged.
    /// </summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Fact]
    public async Task TranslateAsync_DialogueGlossaryTerms_RestoreConfiguredTargets()
    {
        var glossaryPath = CreateGlossaryFile(
            """
            [
              {
                "source_text": "Triple Triad",
                "target_text": "Triple Triad [GLOSSARY-OK]"
              }
            ]
            """);

        try
        {
            StructuredDialogueGlossaryStore.Clear();
            (await StructuredDialogueGlossaryStore.RefreshAsync(glossaryPath, CancellationToken.None)).Should().BeTrue();

            var translator = new EchoDialogueTranslator();
            var service = new TranslationService(
                text => text,
                translator,
                translationEngine: 8);
            var context = new DialogueTranslationContext(
                "Talk",
                "gold-saucer",
                "Roland",
                []);

            var result = await service.TranslateAsync(
                "Triple Triad is popular here.",
                new SourceClientLanguage("en", "en"),
                "pt-BR",
                context,
                TranslationSurfaceGroup.Dialogue);

            result.Should().Be("Triple Triad [GLOSSARY-OK] is popular here.");
            translator.ContextAwareInputs.Should().ContainSingle();
            translator.ContextAwareInputs[0].Should().NotContain("Triple Triad");
        }
        finally
        {
            StructuredDialogueGlossaryStore.Clear();
            File.Delete(glossaryPath);
        }
    }

    /// <summary>
    ///     Ensures a provider response that damages a required glossary marker
    ///     follows the existing sanitized-source fallback path.
    /// </summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Fact]
    public async Task TranslateAsync_DialogueGlossaryMarkerDamage_FallsBackToSanitizedSource()
    {
        var glossaryPath = CreateGlossaryFile(
            """
            [
              {
                "source_text": "Triple Triad",
                "target_text": "Triple Triad [GLOSSARY-OK]"
              }
            ]
            """);

        try
        {
            StructuredDialogueGlossaryStore.Clear();
            (await StructuredDialogueGlossaryStore.RefreshAsync(glossaryPath, CancellationToken.None)).Should().BeTrue();

            var failureReasons = new List<string>();
            var translator = new EchoDialogueTranslator
            {
                ResponseFactory = _ => "The provider ignored the required marker.",
            };
            var service = new TranslationService(
                text => text,
                translator,
                translationEngine: 8,
                recordTransientFailedTranslation: (text, source, target, engine, reason, ttl) =>
                    failureReasons.Add(reason));
            var context = new DialogueTranslationContext(
                "Talk",
                "gold-saucer",
                "Roland",
                []);

            var result = await service.TranslateAsync(
                "Triple Triad is popular here.",
                new SourceClientLanguage("en", "en"),
                "pt-BR",
                context,
                TranslationSurfaceGroup.Dialogue);

            result.Should().Be("Triple Triad is popular here.");
            failureReasons.Should().ContainSingle("missing-required-marker");
        }
        finally
        {
            StructuredDialogueGlossaryStore.Clear();
            File.Delete(glossaryPath);
        }
    }

    /// <summary>Manual retranslation still uses the selected dialogue contract without a translatable name.</summary>
    /// <param name="speaker">The current speaker or its placeholder.</param>
    /// <param name="translateSpeaker">Whether name translation is enabled.</param>
    [Theory]
    [InlineData("Guard", false)]
    [InlineData("???", true)]
    [InlineData("", true)]
    public async Task TranslateDialogueLineAsync_ManualBodyOnly_UsesStructuredModeAndGlossary(
        string speaker,
        bool translateSpeaker)
    {
        var path = CreateGlossaryFile("""[{"source_text":"Gate","target_text":"Portão"}]""");
        try
        {
            Assert.True(await StructuredDialogueGlossaryStore.RefreshAsync(path, CancellationToken.None));
            var translator = new EchoDialogueTranslator
            {
                ResponseFactory = text => text.Replace("Open the ", "Abra o ", StringComparison.Ordinal),
            };
            var service = new TranslationService(static text => text, translator);
            var route = new TranslationService.TranslatorResolution((int)Echoglossian.TransEngines.ChatGPT, translator)
            {
                Mode = StructuredDialogueMode.Structured,
            };

            var line = await service.TranslateDialogueLineAsync(
                "Open the Gate.", speaker, translateSpeaker, new SourceClientLanguage("en", "en"), "pt-BR",
                null, route, CancellationToken.None, "Talk/Text");

            Assert.Equal("Abra o Portão.", line.TextTranslated);
            Assert.Empty(line.SpeakerTranslated);
            Assert.DoesNotContain("Gate", Assert.Single(translator.ContextAwareInputs));
            Assert.Equal(StructuredDialogueMode.Structured, translator.LastContext.Mode);
            Assert.False(translator.LastContext.TranslateSpeaker);
            Assert.Empty(translator.LastContext.PriorTurns);
        }
        finally
        {
            StructuredDialogueGlossaryStore.Clear();
            File.Delete(path);
        }
    }

    /// <summary>A provider error has priority over a missing marker in an unsuccessful response.</summary>
    /// <param name="status">The HTTP status returned by the adapter.</param>
    /// <param name="expectedReason">The failure reason shown to the player and recorded for retry.</param>
    [Theory]
    [InlineData(401, "llm-authentication-failure")]
    [InlineData(429, "llm-quota-or-rate-limit")]
    public async Task TranslateAsync_ProtectedTermPreservesProviderFailure(int status, string expectedReason)
    {
        var path = CreateGlossaryFile("""[{"source_text":"Gate","target_text":"Portão"}]""");
        try
        {
            Assert.True(await StructuredDialogueGlossaryStore.RefreshAsync(path, CancellationToken.None));
            var translator = new EchoDialogueTranslator
            {
                ResponseFactory = _ => $"[Translation Error: HTTP {status}]",
            };
            var failures = new List<string>();
            var reports = new List<(int Engine, string Reason)>();
            const int engine = (int)Echoglossian.TransEngines.ChatGPT;
            var service = new TranslationService(
                static text => text, translator, engine,
                recordTransientFailedTranslation: (_, _, _, _, reason, _) => failures.Add(reason),
                reportTranslationFailure: (id, failure) => reports.Add((id, failure.FailureReason)));

            var output = await service.TranslateAsync(
                "Open the Gate.", new SourceClientLanguage("en", "en"), "pt-BR",
                new DialogueTranslationContext("BattleTalk", "guard", "Guard", []),
                TranslationSurfaceGroup.Dialogue);

            Assert.DoesNotContain("Gate", Assert.Single(translator.ContextAwareInputs));
            Assert.Equal("Open the Gate.", output);
            Assert.Equal(expectedReason, Assert.Single(failures));
            Assert.Equal((engine, expectedReason), Assert.Single(reports));
        }
        finally
        {
            StructuredDialogueGlossaryStore.Clear();
            File.Delete(path);
        }
    }

    /// <summary>A provider cannot introduce a private glossary marker when no term was protected.</summary>
    [Fact]
    public async Task TranslateDialogueLineAsync_RejectsInjectedMarkerWithoutAGlossaryMatch()
    {
        var translator = new EchoDialogueTranslator
        {
            ResponseFactory = _ => "Fique [[EGLO_GLOSS_0_0000]].",
        };
        var failures = new List<string>();
        var service = new TranslationService(
            static text => text, translator,
            recordTransientFailedTranslation: (_, _, _, _, reason, _) => failures.Add(reason));

        var line = await service.TranslateDialogueLineAsync(
            "Stay here.", "Guard", true, new SourceClientLanguage("en", "en"), "pt-BR",
            new DialogueTranslationContext("Talk", "guard", "Guard", []),
            new TranslationService.TranslatorResolution((int)Echoglossian.TransEngines.ChatGPT, translator),
            CancellationToken.None, "Talk/Text");

        Assert.Equal("unexpected-marker", Assert.Single(failures));
        Assert.Empty(line.TextTranslated);
        Assert.Empty(line.SpeakerTranslated);
    }

    /// <summary>
    ///     Writes one temporary structured dialogue glossary file for one test.
    /// </summary>
    /// <param name="json">The JSON payload to write.</param>
    /// <returns>The temporary glossary file path.</returns>
    private static string CreateGlossaryFile(string json)
    {
        var filePath = Path.Combine(
            Path.GetTempPath(),
            $"{nameof(TranslationServiceDialogueGlossaryProtectionTests)}-{Guid.NewGuid():N}.json");
        File.WriteAllText(filePath, json);
        return filePath;
    }

    /// <summary>
    ///     Minimal dialogue-aware translator used to observe the protected text
    ///     that reaches the provider boundary.
    /// </summary>
    private sealed class EchoDialogueTranslator : ITranslator, IDialogueContextAwareTranslator
    {
        /// <summary>
        ///     Gets the protected dialogue inputs received by the context-aware
        ///     translation path.
        /// </summary>
        public List<string> ContextAwareInputs { get; } = [];

        /// <summary>Gets the last request as received by the adapter.</summary>
        public DialogueTranslationContext LastContext { get; private set; }

        /// <summary>
        ///     Gets or sets the response factory used to emulate provider output.
        /// </summary>
        public Func<string, string> ResponseFactory { get; set; } = text => text;

        /// <inheritdoc />
        public string? Translate(string text, string sourceLanguage, string targetLanguage)
        {
            return text;
        }

        /// <inheritdoc />
        public Task<string?> TranslateAsync(string text, string sourceLanguage, string targetLanguage)
        {
            return Task.FromResult<string?>(text);
        }

        /// <inheritdoc />
        public Task<string?> TranslateAsync(
            string text,
            string sourceLanguage,
            string targetLanguage,
            DialogueTranslationContext dialogueContext)
        {
            this.ContextAwareInputs.Add(text);
            this.LastContext = dialogueContext;
            return Task.FromResult<string?>(this.ResponseFactory(text));
        }
    }
}

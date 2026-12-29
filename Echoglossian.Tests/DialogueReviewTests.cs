// <copyright file="DialogueReviewTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Dalamud.Game;
using Dalamud.Game.Text.Sanitizer;

using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Echoglossian.Translators.Helpers;

using Newtonsoft.Json;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Checks the boundary between stored Google drafts and optional live LLM review.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class DialogueReviewTests : IDisposable
{
    private const string Original = "Go to Gold Saucer, then Gold Saucer again.";
    private const string Draft = "Vá ao pires dourado e depois ao pires dourado de novo.";
    private const string Revised = "Vá ao Disco de Ouro e depois ao Disco de Ouro de novo.";
    private const int Google = (int)Echoglossian.TransEngines.Google;
    private const int Ollama = (int)Echoglossian.TransEngines.Ollama;
    private static readonly StructuredDialogueGlossaryEntry Term = new("Gold Saucer", "Disco de Ouro", "Location", "en", "pt-BR");
    private readonly ReviewTranslator translator = new();

    /// <summary>Uses a synthetic glossary with competing entries and language scopes.</summary>
    public DialogueReviewTests()
    {
        StructuredDialogueGlossaryStore.ResetForTests((_, _) => Task.FromResult(
            new StructuredDialogueGlossaryLoadResult(true,
                [
                    new("Gold", "Ouro"),
                    new("Gold Saucer", "Or", null, "en", "fr"),
                    new("Gold Saucer", "Outro", null, "de", "pt-BR"),
                    Term,
                    new("Gold Saucer", "Duplicado"),
                    new("Coerthas", "Coerthas"),
                    new("スフェーン", "Sphene", null, "ja", "pt-BR"),
                    new("スフェーン", "斯菲恩", null, "ja", "zh-Hans"),
                    new("スフェーン", "스펜", null, "ja", "ko"),
                    new("Sphene", "スフェーン", null, "en", "ja"),
                ], 0, null)));
    }

    /// <inheritdoc />
    public void Dispose() => StructuredDialogueGlossaryStore.ResetForTests();

    /// <summary>Existing configurations remain single-pass and pending choices are immutable.</summary>
    [Fact]
    public void Settings_LegacyAndInvalidValuesUseAutoAndPendingSaveRemainsIndependent()
    {
        var config = JsonConvert.DeserializeObject<Config>("{}")!;
        Assert.False(config.ReviewGoogleDialogueWithLlm);
        Assert.Equal(StructuredDialogueMode.Auto, config.GetDialogueMode(Ollama));
        var invalid = JsonConvert.DeserializeObject<Config>($"{{'DialogueModeByEngine':{{'{Ollama}':99}}}}")!;
        Assert.Equal(StructuredDialogueMode.Auto, invalid.GetDialogueMode(Ollama));
        var missing = JsonConvert.DeserializeObject<Config>("{'DialogueModeByEngine':null}")!;
        Assert.Equal(StructuredDialogueMode.Auto, missing.GetDialogueMode(Ollama));

        config.SetDialogueMode(Ollama, StructuredDialogueMode.PlainText);
        config.SetDialogueMode(Google, StructuredDialogueMode.Structured);
        config.SetDialogueMode((int)Echoglossian.TransEngines.ChatGPT, StructuredDialogueMode.Structured);
        config.ReviewGoogleDialogueWithLlm = true;
        var pending = config.CreatePersistenceSnapshot();
        config.SetDialogueMode(Ollama, StructuredDialogueMode.Auto);
        config.ReviewGoogleDialogueWithLlm = false;
        var saved = JsonConvert.DeserializeObject<Config>(JsonConvert.SerializeObject(pending))!;
        Assert.True(saved.ReviewGoogleDialogueWithLlm);
        Assert.Equal(StructuredDialogueMode.PlainText, saved.GetDialogueMode(Ollama));
        Assert.Equal(StructuredDialogueMode.Auto, saved.GetDialogueMode(Google));
        Assert.Equal(StructuredDialogueMode.Structured, saved.GetDialogueMode((int)Echoglossian.TransEngines.ChatGPT));
        Assert.False(config.DialogueModeByEngine.ContainsKey(Ollama));
    }

    /// <summary>Exercises the production route with a configured local model without issuing requests.</summary>
    [Fact]
    public void CaptureReviewer_OnlyConfiguredGoogleDialogueOptsInAndDirectOverrideWins()
    {
        var config = new Config
        {
            ChosenTransEngine = Google,
            DialogueLlmEngine = Ollama,
            DialogueLlmEngineKey = "Ollama",
            OllamaUrl = "http://localhost:11434",
            OllamaModel = "test",
            EnableDialogueGlossaryInjection = true,
        };
        config.SetDialogueMode(Ollama, StructuredDialogueMode.PlainText);
        var service = new TranslationService(config, new CapturingPluginLog(), new Sanitizer(ClientLanguage.English));
        Assert.Null(service.CaptureTranslatorResolution(Google, TranslationSurfaceGroup.Dialogue).Reviewer);
        config.ReviewGoogleDialogueWithLlm = true;
        Assert.Null(service.CaptureTranslatorResolution(Google, TranslationSurfaceGroup.Default).Reviewer);
        Assert.Equal(Echoglossian.TransEngines.Google, LlmSurfaceGroupRoutingPolicy.ResolveEngine(config, TranslationSurfaceGroup.Dialogue));
        var capture = service.CaptureTranslatorResolution(Google, TranslationSurfaceGroup.Dialogue);
        Assert.IsType<OllamaTranslator>(capture.Reviewer);
        Assert.Equal(StructuredDialogueMode.PlainText, capture.Mode);
        config.SetDialogueMode(Ollama, StructuredDialogueMode.Structured);
        config.UseDialogueLlmOverride = true;
        Assert.False(LlmSurfaceGroupRoutingPolicy.TryResolveGoogleReviewer(config, out _));
        Assert.Equal(Echoglossian.TransEngines.Ollama, LlmSurfaceGroupRoutingPolicy.ResolveEngine(config, TranslationSurfaceGroup.Dialogue));
        var direct = service.CaptureTranslatorResolution(Ollama, TranslationSurfaceGroup.Dialogue);
        Assert.Equal(StructuredDialogueMode.Structured, direct.Mode);
        Assert.Null(direct.Reviewer);
        Assert.Equal(StructuredDialogueMode.PlainText, capture.Mode);
        config.UseDialogueLlmOverride = false;
        config.EnableDialogueGlossaryInjection = false;
        Assert.False(LlmSurfaceGroupRoutingPolicy.TryResolveGoogleReviewer(config, out _));
        config.EnableDialogueGlossaryInjection = true;
        config.ChosenTransEngine = (int)Echoglossian.TransEngines.Deepl;
        Assert.False(LlmSurfaceGroupRoutingPolicy.TryResolveGoogleReviewer(config, out _));
        config.ChosenTransEngine = Google;
        config.OllamaModel = string.Empty;
        Assert.False(LlmSurfaceGroupRoutingPolicy.TryResolveGoogleReviewer(config, out _));
    }

    /// <summary>Checks draft delivery, language scope, longest-match selection and plain review instructions.</summary>
    [Fact]
    public async Task ReviewDraft_OnlySendsApplicableTermsOnceAndKeepsLanguageAndMode()
    {
        await LoadGlossaryAsync();
        Assert.Equal(Revised, await this.ReviewAsync());
        Assert.Equal((Original, "en", "pt-BR"), this.translator.Input);
        var context = Assert.Single(this.translator.Requests);
        Assert.Equal(Draft, context.Draft);
        Assert.Equal(Term, Assert.Single(context.Glossary!));
        Assert.Equal(StructuredDialogueMode.PlainText, context.Mode);
        Assert.Empty(context.PriorTurns);
        var prompt = DialogueContextPromptHelper.AppendDialogueContext(Original, context, static text => text);
        Assert.Contains(Original, prompt);
        using var data = System.Text.Json.JsonDocument.Parse(prompt[prompt.IndexOf('{')..]);
        Assert.Equal(Draft, data.RootElement.GetProperty("translation_draft").GetString());
        Assert.Equal(Term.TargetText, Assert.Single(data.RootElement.GetProperty("glossary").EnumerateArray()).GetProperty("target_text").GetString());
    }

    /// <summary>Only the requested language's exact term applies, including unspaced East Asian text.</summary>
    [Theory]
    [InlineData("ja", "pt-BR", "王女スフェーンは？", "Onde está a princesa Sphene?", "Sphene")]
    [InlineData("ja", "zh-Hans", "スフェーンは？", "斯菲恩在哪里？", "斯菲恩")]
    [InlineData("ja", "ko", "スフェーンは？", "스펜은 어디에?", "스펜")]
    [InlineData("en", "ja", "Where is Sphene?", "王女スフェーンはどこ？", "スフェーン")]
    public async Task ReviewDraft_MatchesTermsAcrossLanguages(
        string source, string target, string original, string revision, string term)
    {
        await LoadGlossaryAsync();
        this.translator.Answer = () => Task.FromResult<string?>(revision);

        Assert.Equal(revision, await this.ReviewAsync(original, source: source, target: target));
        Assert.Equal((original, source, target), this.translator.Input);
        Assert.Equal(term, Assert.Single(Assert.Single(this.translator.Requests).Glossary!).TargetText);
    }

    /// <summary>Natural brackets and quoted dialogue survive validation without changing punctuation.</summary>
    [Theory]
    [InlineData("\"Disco de Ouro\"")]
    [InlineData("[Disco de Ouro] Chegamos!")]
    [InlineData("Ao Disco de Ouros? Não, ao “Disco de Ouro”.")]
    public async Task ReviewDraft_PreservesNaturalQuotationAndBrackets(string revision)
    {
        await LoadGlossaryAsync();
        this.translator.Answer = () => Task.FromResult<string?>(revision);
        Assert.Equal(revision, await this.ReviewAsync());
    }

    /// <summary>A damaged ordinary translation cannot suppress a later valid marker-preserving completion.</summary>
    [Fact]
    public void DialogueCache_RejectsMissingDuplicatedAndForeignMarkers()
    {
        const string first = "[[EGLO_GLOSS_0_0000]]";
        const string second = "[[EGLO_GLOSS_0_0001]]";
        var context = new DialogueTranslationContext("Talk", "s", "Guide", []);
        var line = first + " and " + second;
        Assert.True(context.CanCache(line, second + " e " + first));
        Assert.False(context.CanCache(line, first));
        Assert.False(context.CanCache(line, first + second + first));
        Assert.False(context.CanCache("Hello.", "Olá. " + first));
    }

    /// <summary>Does not send a request without a valid draft and an applicable term.</summary>
    [Fact]
    public async Task ReviewDraft_NoTermOrUnusableDraftSkipsReviewer()
    {
        Assert.Equal(Draft, await this.ReviewAsync());
        await LoadGlossaryAsync();
        Assert.Equal(Draft, await this.ReviewAsync(original: "Golden Saucer"));
        Assert.Equal(Original, await this.ReviewAsync(draft: Original));
        Assert.Equal(string.Empty, await this.ReviewAsync(draft: string.Empty));
        Assert.Equal("[Translation Error: HTTP 401]", await this.ReviewAsync(draft: "[Translation Error: HTTP 401]"));
        Assert.Equal(Draft, await this.ReviewAsync(enabled: false));
        Assert.Empty(this.translator.Requests);
    }

    /// <summary>Missing terminology, malformed output and errors do not poison the next review.</summary>
    [Theory]
    [InlineData("empty")]
    [InlineData("untranslated")]
    [InlineData("missing-term")]
    [InlineData("term-suffix")]
    [InlineData("term-prefix")]
    [InlineData("marker")]
    [InlineData("error")]
    [InlineData("json")]
    [InlineData("json-array")]
    [InlineData("annotated-json")]
    [InlineData("annotated-fence")]
    [InlineData("truncated-array")]
    [InlineData("string-array")]
    [InlineData("truncated-object")]
    [InlineData("timeout")]
    [InlineData("exception")]
    public async Task ReviewDraft_UnusableResponseRetainsDraftAndAllowsRetry(string scenario)
    {
        await LoadGlossaryAsync();
        this.translator.Answer = () => scenario switch
        {
            "empty" => Task.FromResult<string?>(null),
            "untranslated" => Task.FromResult<string?>(Original),
            "missing-term" => Task.FromResult<string?>("Vá ao pires."),
            "term-suffix" => Task.FromResult<string?>("Vá ao Disco de Ouros."),
            "term-prefix" => Task.FromResult<string?>("Vá ao SuperDisco de Ouro."),
            "marker" => Task.FromResult<string?>("Disco de Ouro [[EGLO_GLOSS_0_0000]]"),
            "error" => Task.FromResult<string?>("[Translation Error: Disco de Ouro]"),
            "json" => Task.FromResult<string?>("{\"text\":\"Disco de Ouro\"}"),
            "json-array" => Task.FromResult<string?>("[{\"text_translated\":\"Disco de Ouro\"}]"),
            "annotated-json" => Task.FromResult<string?>("Aqui está: {\"text_translated\":\"Disco de Ouro\"}"),
            "annotated-fence" => Task.FromResult<string?>("Revisão:\n```json\n{\"text_translated\":\"Disco de Ouro\"}\n```"),
            "truncated-array" => Task.FromResult<string?>("[ {\"text_translated\":\"Disco de Ouro\""),
            "string-array" => Task.FromResult<string?>("[\"Disco de Ouro\"]"),
            "truncated-object" => Task.FromResult<string?>("{\"text_translated\":\"Disco de Ouro\""),
            "timeout" => Task.FromException<string?>(new TimeoutException()),
            "exception" => throw new HttpRequestException("synthetic"),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        Assert.Equal(Draft, await this.ReviewAsync());
        this.translator.Answer = static () => Task.FromResult<string?>(Revised);
        Assert.Equal(Revised, await this.ReviewAsync());
        Assert.Equal(2, this.translator.Requests.Count);
    }

    /// <summary>Changing the glossary invalidates an in-flight review. Caller cancellation propagates.</summary>
    [Fact]
    public async Task ReviewDraft_RejectsLateReviewAfterClearAndPropagatesCancellation()
    {
        await LoadGlossaryAsync();
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        this.translator.Answer = () => gate.Task;
        var first = this.ReviewAsync();
        Assert.Single(this.translator.Requests);
        StructuredDialogueGlossaryStore.Clear();
        gate.SetResult(Revised);
        Assert.Equal(Draft, await first);
        await LoadGlossaryAsync();
        using var cancellation = new CancellationTokenSource();
        var blocked = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        this.translator.Answer = () => blocked.Task;
        var second = this.ReviewAsync(token: cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        blocked.SetResult(Revised);
        Assert.Equal(2, this.translator.Requests.Count);
    }

    /// <summary>Keys distinguish review modes, drafts, terms, languages and name translation.</summary>
    [Fact]
    public void DialogueCache_DistinguishesReviewInputsFromRegularTranslations()
    {
        var review = new DialogueTranslationContext("Talk", "s", "Guide", []) { Glossary = [Term], Draft = Draft, GlossaryGeneration = 1 };
        var key = Key(review);
        Assert.NotEqual(key, Key(review with { Mode = StructuredDialogueMode.Structured }));
        Assert.NotEqual(key, Key(review with { Draft = null }));
        Assert.NotEqual(key, Key(review with { Draft = "another draft" }));
        Assert.NotEqual(key, Key(review with { Glossary = [Term with { TargetText = "Outro" }] }));
        Assert.NotEqual(key, Key(review with { GlossaryGeneration = 2 }));
        Assert.NotEqual(key, Key(review with { TranslateSpeaker = true }));
        Assert.NotEqual(key, DialogueContextPromptHelper.BuildDialogueContextCacheKey(Original, "fr", "pt-BR", review));
        Assert.NotEqual(key, DialogueContextPromptHelper.BuildDialogueContextCacheKey(Original, "en", "de", review));
    }

    /// <summary>Builds a review key for one language pair.</summary>
    private static string Key(DialogueTranslationContext context) =>
        DialogueContextPromptHelper.BuildDialogueContextCacheKey(Original, "en", "pt-BR", context);

    /// <summary>Publishes the fixture using the normal glossary store.</summary>
    private static async Task LoadGlossaryAsync() =>
        Assert.True(await StructuredDialogueGlossaryStore.RefreshAsync("review.json", CancellationToken.None));

    /// <summary>Reviews a draft on the captured synthetic Google route.</summary>
    private Task<string> ReviewAsync(string original = Original, string draft = Draft, bool enabled = true,
        string source = "en", string target = "pt-BR", CancellationToken token = default)
    {
        var service = new TranslationService(static text => text, this.translator);
        var resolution = new TranslationService.TranslatorResolution(Google, this.translator)
        {
            Mode = StructuredDialogueMode.PlainText,
            Reviewer = enabled ? this.translator : null,
        };
        return service.ReviewDialogueDraftAsync(original, draft, new SourceClientLanguage(source, source), target, Google, resolution, token);
    }

    /// <summary>Records review inputs while rejecting accidental requests on the primary path.</summary>
    private sealed class ReviewTranslator : ITranslator, IDialogueContextAwareTranslator
    {
        internal List<DialogueTranslationContext> Requests { get; } = [];

        internal (string Text, string Source, string Target) Input { get; private set; }

        internal Func<Task<string?>> Answer { get; set; } = static () => Task.FromResult<string?>(Revised);

        /// <inheritdoc />
        public string? Translate(string text, string sourceLanguage, string targetLanguage) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<string?> TranslateAsync(string text, string sourceLanguage, string targetLanguage) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<string?> TranslateAsync(string text, string sourceLanguage, string targetLanguage, DialogueTranslationContext dialogueContext)
        {
            this.Requests.Add(dialogueContext);
            this.Input = (text, sourceLanguage, targetLanguage);
            return this.Answer();
        }
    }
}

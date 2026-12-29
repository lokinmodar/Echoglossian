// <copyright file="NativeDialogueHandlerLifecycleTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.LanguagesHandling;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.AddonHandlers.Talk;
using Echoglossian.Translators;

using Xunit;

using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Tests;

/// <summary>
///     Covers source ownership through real dialogue handler lifecycle and
///     asynchronous completion seams without a live native addon.
/// </summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class NativeDialogueHandlerLifecycleTests : IDisposable
{
    private readonly int originalLanguageInt;
    private readonly Dictionary<int, LanguageInfo> originalLanguages;

    /// <summary>
    ///     Initializes the target language used by dialogue session identities.
    /// </summary>
    public NativeDialogueHandlerLifecycleTests()
    {
        DialogueTranslationSessionStore.Clear();
        this.originalLanguageInt = PluginEntry.LanguageInt;
        this.originalLanguages = PluginEntry.LangDict;
        PluginEntry.LanguageInt = 81;
        PluginEntry.LangDict = new Dictionary<int, LanguageInfo>
        {
            [81] = new LanguageInfo(
                "pt-BR",
                "Brazilian Portuguese",
                string.Empty,
                string.Empty,
                []),
            [82] = new LanguageInfo(
                "ja",
                "Japanese",
                string.Empty,
                string.Empty,
                []),
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        DialogueTranslationSessionStore.Clear();
        PluginEntry.LanguageInt = this.originalLanguageInt;
        PluginEntry.LangDict = this.originalLanguages;
    }

    /// <summary>
    ///     Ensures Talk and BattleTalk history cannot cross a source-client
    ///     transition for the same speaker, engine, and target.
    /// </summary>
    [Fact]
    public void DialogueSessionKeys_DifferentSource_Differ()
    {
        var translationService = CreateTranslationService(new ControlledTranslator());
        var talkHandler = CreateTalkHandler(translationService);
        var battleTalkHandler = CreateBattleTalkHandler(translationService);
        var english = new SourceClientLanguage("en", "en");
        var german = new SourceClientLanguage("de", "de");

        Assert.NotEqual(
            talkHandler.BuildDialogueSessionKey("Alphinaud", english),
            talkHandler.BuildDialogueSessionKey("Alphinaud", german));
        Assert.NotEqual(
            battleTalkHandler.BuildDialogueSessionKey("Alphinaud", english),
            battleTalkHandler.BuildDialogueSessionKey("Alphinaud", german));
    }

    /// <summary>
    ///     Ensures the handler's source lifecycle invalidation clears both the
    ///     published overlay and the active replacement state.
    /// </summary>
    [Fact]
    public async Task TalkHandler_SourceInvalidation_ClearsOverlayAndReplacement()
    {
        var translator = new ControlledTranslator();
        var overlayUpdates = 0;
        var overlayClears = 0;
        var handler = CreateTalkHandler(
            CreateTranslationService(translator),
            () => overlayUpdates++,
            () => overlayClears++);
        var english = new SourceClientLanguage("en", "en");
        var german = new SourceClientLanguage("de", "de");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation(
            "Alphinaud",
            "Understood.",
            english,
            out var requestId,
            out var sourceOperation));

        var resolution = handler.ResolveTranslationAsync(
            "Alphinaud",
            "Understood.",
            requestId,
            english,
            sourceOperation,
            DialogueHistoryLimits.Default,
            sourceOperation.CancellationToken);
        await translator.WaitForRequestAsync();
        translator.Complete("Entendido.");
        await resolution;

        Assert.Equal(1, overlayUpdates);
        Assert.True(handler.TryGetCurrentResolvedTranslation(
            english,
            out _,
            out _,
            out _,
            out _));

        handler.InvalidateStateForSource(german);

        Assert.True(overlayClears > 0);
        Assert.False(handler.TryGetCurrentResolvedTranslation(
            german,
            out _,
            out _,
            out _,
            out _));
    }

    /// <summary>
    ///     Ensures an English callback completing after German source
    ///     invalidation cannot republish stale overlay output.
    /// </summary>
    [Fact]
    public async Task TalkHandler_StaleAsyncCallback_CannotRepublish()
    {
        var translator = new ControlledTranslator();
        var overlayUpdates = 0;
        var handler = CreateTalkHandler(
            CreateTranslationService(translator),
            () => overlayUpdates++,
            static () => { });
        var english = new SourceClientLanguage("en", "en");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation(
            "Alphinaud",
            "Understood.",
            english,
            out var requestId,
            out var sourceOperation));
        var resolution = handler.ResolveTranslationAsync(
            "Alphinaud",
            "Understood.",
            requestId,
            english,
            sourceOperation,
            DialogueHistoryLimits.Default,
            sourceOperation.CancellationToken);
        await translator.WaitForRequestAsync();

        handler.InvalidateStateForSource(
            new SourceClientLanguage("de", "de"));
        translator.Complete("Entendido.");
        await resolution;

        Assert.Equal(0, overlayUpdates);
    }

    /// <summary>
    ///     Ensures a Talk completion captured under one target and policy does
    ///     not persist or publish after the same source rebuilds under another
    ///     full operation scope.
    /// </summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Fact]
    public async Task TalkHandler_TargetAndPolicyChange_RejectsInFlightCompletion()
    {
        var translator = new ControlledTranslator();
        var configuration = new Config
        {
            TranslateTalk = true,
            TalkTranslationDisplayMode =
                JournalTranslationDisplayMode.TooltipTranslation,
            Lang = 81,
            ChosenTransEngine = 0,
            TranslateAlreadyTranslatedTexts = false,
        };
        TalkMessage? persistedMessage = null;
        var overlayUpdates = 0;
        var handler = CreateTalkHandler(
            CreateTranslationService(translator),
            () => overlayUpdates++,
            static () => { },
            configuration,
            message =>
            {
                persistedMessage = message;
                return Task.FromResult(string.Empty);
            });
        var english = new SourceClientLanguage("en", "en");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation(
            "Alphinaud",
            "Understood.",
            english,
            out var requestId,
            out var sourceOperation));
        var resolution = handler.ResolveTranslationAsync(
            "Alphinaud",
            "Understood.",
            requestId,
            english,
            sourceOperation,
            DialogueHistoryLimits.Default,
            sourceOperation.CancellationToken);
        await translator.WaitForRequestAsync();

        configuration.Lang = 82;
        configuration.ChosenTransEngine = 8;
        configuration.TranslateAlreadyTranslatedTexts = true;
        handler.InvalidateStateForSource(english);
        translator.Complete("Entendido.");
        await resolution;

        Assert.Null(persistedMessage);
        Assert.Equal(0, overlayUpdates);
        Assert.False(handler.TryGetCurrentResolvedTranslation(
            english,
            out _,
            out _,
            out _,
            out _));
    }

    /// <summary>
    ///     Ensures source retirement cancels an in-progress dialogue write so
    ///     a result cannot commit after its captured scope has changed.
    /// </summary>
    [Fact]
    public async Task TalkHandler_RetiredScope_CancelsPendingPersistence()
    {
        var translator = new ControlledTranslator();
        var persistenceStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObserved = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = CreateTalkHandler(
            CreateTranslationService(translator),
            insertTalkMessageWithCancellationAsync: async (_, cancellationToken) =>
            {
                persistenceStarted.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    cancellationObserved.TrySetResult(true);
                    throw;
                }

                return string.Empty;
            });
        var english = new SourceClientLanguage("en", "en");
        var german = new SourceClientLanguage("de", "de");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation(
            "Alphinaud",
            "Understood.",
            english,
            out var requestId,
            out var sourceOperation));
        var resolution = handler.ResolveTranslationAsync(
            "Alphinaud",
            "Understood.",
            requestId,
            english,
            sourceOperation,
            DialogueHistoryLimits.Default,
            sourceOperation.CancellationToken);
        await translator.WaitForRequestAsync();
        translator.Complete("Entendido.");
        await persistenceStarted.Task;

        handler.InvalidateStateForSource(german);
        await resolution;

        Assert.True(await cancellationObserved.Task);
    }

    /// <summary>
    ///     Ensures unloading a Talk handler before any source capture safely
    ///     disposes its owned operations.
    /// </summary>
    [Fact]
    public void TalkHandler_FreshUnload_DoesNotThrow()
    {
        var handler = CreateTalkHandler(
            CreateTranslationService(new ControlledTranslator()));

        var unloadException = Record.Exception(handler.OnPluginUnload);

        Assert.Null(unloadException);
    }

    /// <summary>
    ///     Ensures the managed Talk capture callback returns while database
    ///     lookup remains suspended and publishes only after lookup completes.
    /// </summary>
    [Fact]
    public async Task TalkHandler_SuspendedDatabaseLookup_DoesNotBlockCaptureCallback()
    {
        using var lookupStarted = new ManualResetEventSlim();
        using var releaseLookupPrefix = new ManualResetEventSlim();
        using var captureReturned = new ManualResetEventSlim();
        var lookupCompletion = new TaskCompletionSource<TalkMessage?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var overlayPublished = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var overlayUpdates = 0;
        using var handler = CreateTalkHandler(
            CreateTranslationService(new ControlledTranslator()),
            () =>
            {
                overlayUpdates++;
                overlayPublished.TrySetResult(true);
            },
            findTalkMessageAsync: async (_, cancellationToken) =>
            {
                lookupStarted.Set();
                releaseLookupPrefix.Wait();
                return await lookupCompletion.Task.WaitAsync(cancellationToken);
            });
        var english = new SourceClientLanguage("en", "en");
        var captureAccepted = false;
        var captureThread = new Thread(
            () =>
            {
                captureAccepted = handler.TryQueueTranslation(
                    "Alphinaud",
                    "Understood.",
                    english);
                captureReturned.Set();
            });

        handler.InvalidateStateForSource(english);

        try
        {
            captureThread.Start();

            Assert.True(lookupStarted.Wait(TimeSpan.FromSeconds(1)));
            Assert.True(captureReturned.Wait(TimeSpan.FromSeconds(1)));
            Assert.True(captureAccepted);
        }
        finally
        {
            releaseLookupPrefix.Set();
            captureThread.Join(TimeSpan.FromSeconds(1));
        }

        Assert.False(lookupCompletion.Task.IsCompleted);
        Assert.True(handler.IsTranslationInFlight);
        Assert.Equal(0, overlayUpdates);
        Assert.False(handler.TryGetCurrentResolvedTranslation(
            english,
            out _,
            out _,
            out _,
            out _));

        lookupCompletion.TrySetResult(CreateStoredTalkMessage(
            "Alphinaud",
            "Understood.",
            "Entendido."));
        await overlayPublished.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.False(handler.IsTranslationInFlight);
        Assert.Equal(1, overlayUpdates);
        Assert.True(handler.TryGetCurrentResolvedTranslation(
            english,
            out _,
            out var translatedText,
            out _,
            out _));
        Assert.Equal("Entendido.", translatedText);
    }

    /// <summary>
    ///     Ensures a suspended database result for line A cannot publish over
    ///     the newer managed state captured for line B.
    /// </summary>
    [Fact]
    public async Task TalkHandler_StaleDatabaseResult_CannotReplaceNewerManagedState()
    {
        var lookupStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var lookupCompletion = new TaskCompletionSource<TalkMessage?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var overlayUpdates = 0;
        using var handler = CreateTalkHandler(
            CreateTranslationService(new ControlledTranslator()),
            () => overlayUpdates++,
            findTalkMessageAsync: async (_, cancellationToken) =>
            {
                lookupStarted.TrySetResult(true);
                return await lookupCompletion.Task.WaitAsync(cancellationToken);
            });
        var english = new SourceClientLanguage("en", "en");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation(
            "Alphinaud",
            "Line A",
            english,
            out var lineARequestId,
            out var lineAOperation));
        var lineAResolution = handler.ResolveTranslationAsync(
            "Alphinaud",
            "Line A",
            lineARequestId,
            english,
            lineAOperation,
            DialogueHistoryLimits.Default,
            lineAOperation.CancellationToken);
        await lookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.True(handler.TryQueueTranslation(
            "Alphinaud",
            "Line B",
            english,
            out _,
            out _));

        lookupCompletion.TrySetResult(CreateStoredTalkMessage(
            "Alphinaud",
            "Line A",
            "Linha A"));
        await lineAResolution;

        Assert.True(handler.IsTranslationInFlight);
        Assert.Equal(0, overlayUpdates);
        Assert.False(handler.TryGetCurrentResolvedTranslation(
            english,
            out _,
            out _,
            out _,
            out _));
    }

    /// <summary>
    ///     Ensures the first fresh Talk line forwards resolved interlocutor
    ///     hints to a context-aware translator without requiring prior turns.
    /// </summary>
    [Fact]
    public async Task TalkHandler_FirstFreshLine_PassesInterlocutorHintsToContextAwareTranslator()
    {
        var translator = new ContextAwareRecordingTranslator();
        using var handler = CreateTalkHandler(
            CreateTranslationService(translator),
            resolveInterlocutorHintsAsync: static (_, _, _, _) =>
                Task.FromResult(CreateInterlocutorHints()));
        var english = new SourceClientLanguage("en", "en");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation("Krile", "Stay close.", english));

        var context = await translator.WaitForDialogueContextAsync();

        Assert.Empty(context.PriorTurns);
        Assert.Equal("Alphinaud", context.AddresseeHint);
        Assert.Equal("male", context.AddresseeGenderHint);
    }

    /// <summary>
    ///     Ensures auxiliary Talk metadata failures fall back to an empty hint
    ///     set without aborting the normal dialogue translation.
    /// </summary>
    [Fact]
    public async Task TalkHandler_InterlocutorResolverFailure_ContinuesWithoutHints()
    {
        var translator = new ContextAwareRecordingTranslator();
        using var handler = CreateTalkHandler(
            CreateTranslationService(translator),
            resolveInterlocutorHintsAsync: static (_, _, _, _) =>
                Task.FromException<DialogueInterlocutorHints>(
                    new InvalidOperationException("Metadata lookup failed.")));
        var english = new SourceClientLanguage("en", "en");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation("Krile", "Stay close.", english));

        var context = await translator.WaitForDialogueContextAsync()
            .WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Null(context.AddresseeHint);
        Assert.Null(context.MetadataProvenance);
    }

    /// <summary>Changing the line or source cancels metadata work before it can reach the LLM.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task DialogueChange_CancelsPendingInterlocutorHintResolution(bool battle, bool changeSource)
    {
        var translator = new ContextAwareRecordingTranslator();
        var service = CreateTranslationService(translator);
        var source = new SourceClientLanguage("en", "en");
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hints = new TaskCompletionSource<DialogueInterlocutorHints>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var talk = CreateTalkHandler(service, resolveInterlocutorHintsAsync: ResolveHints);
        using var battleTalk = CreateBattleTalkHandler(service, resolveInterlocutorHintsAsync: ResolveHints);
        talk.InvalidateStateForSource(source);
        battleTalk.InvalidateStateForSource(source);
        Assert.True(battle
            ? battleTalk.TryQueueTranslation("Krile", "Stay close.", source, out var id, out var operation)
            : talk.TryQueueTranslation("Krile", "Stay close.", source, out id, out operation));
        var pending = battle
            ? battleTalk.ResolveTranslationAsync("Krile", "Stay close.", id, source, operation,
                DialogueHistoryLimits.Default, operation.CancellationToken)
            : talk.ResolveTranslationAsync("Krile", "Stay close.", id, source, operation,
                DialogueHistoryLimits.Default, operation.CancellationToken);
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(token.IsCancellationRequested);

        if (changeSource)
        {
            var german = new SourceClientLanguage("de", "de");
            talk.InvalidateStateForSource(german);
            battleTalk.InvalidateStateForSource(german);
        }
        else
        {
            Assert.True(battle
                ? battleTalk.TryQueueTranslation("Krile", "Go.", source, out _, out _)
                : talk.TryQueueTranslation("Krile", "Go.", source, out _, out _));
            Assert.False(operation.CancellationToken.IsCancellationRequested);
        }

        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(token.IsCancellationRequested);
        Assert.Equal(0, translator.Calls);
        Assert.Empty(DialogueTranslationSessionStore.GetSnapshots());

        Task<DialogueInterlocutorHints> ResolveHints(
            string name, string text, SourceClientLanguage language, CancellationToken cancellationToken)
        {
            started.SetResult(cancellationToken);
            return hints.Task.WaitAsync(cancellationToken);
        }
    }

    /// <summary>
    ///     Ensures a reusable Talk database row bypasses interlocutor-hint
    ///     resolution entirely.
    /// </summary>
    [Fact]
    public async Task TalkHandler_ReusedDatabaseTranslation_DoesNotResolveInterlocutorHints()
    {
        var resolverCalls = 0;
        var overlayPublished = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = CreateTalkHandler(
            CreateTranslationService(new ControlledTranslator()),
            () => overlayPublished.TrySetResult(true),
            findTalkMessageAsync: static (_, _) => Task.FromResult<TalkMessage?>(
                CreateStoredTalkMessage("Krile", "Stay close.", "Fique perto.")),
            resolveInterlocutorHintsAsync: (_, _, _, _) =>
            {
                resolverCalls++;
                return Task.FromResult(CreateInterlocutorHints());
            });
        var english = new SourceClientLanguage("en", "en");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation("Krile", "Stay close.", english));
        await overlayPublished.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(0, resolverCalls);
    }

    /// <summary>
    ///     Ensures the managed BattleTalk capture callback returns while database
    ///     lookup remains suspended and publishes only after lookup completes.
    /// </summary>
    [Fact]
    public async Task BattleTalkHandler_SuspendedDatabaseLookup_DoesNotBlockCaptureCallback()
    {
        using var lookupStarted = new ManualResetEventSlim();
        using var releaseLookupPrefix = new ManualResetEventSlim();
        using var captureReturned = new ManualResetEventSlim();
        var lookupCompletion = new TaskCompletionSource<BattleTalkMessage?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var overlayPublished = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var overlayUpdates = 0;
        using var handler = CreateBattleTalkHandler(
            CreateTranslationService(new ControlledTranslator()),
            () =>
            {
                overlayUpdates++;
                overlayPublished.TrySetResult(true);
            },
            findBattleTalkMessageAsync: async (_, cancellationToken) =>
            {
                lookupStarted.Set();
                releaseLookupPrefix.Wait();
                return await lookupCompletion.Task.WaitAsync(cancellationToken);
            });
        var english = new SourceClientLanguage("en", "en");
        var captureAccepted = false;
        var captureThread = new Thread(
            () =>
            {
                captureAccepted = handler.TryQueueTranslation(
                    "Alphinaud",
                    "Understood.",
                    english);
                captureReturned.Set();
            });

        handler.InvalidateStateForSource(english);

        try
        {
            captureThread.Start();

            Assert.True(lookupStarted.Wait(TimeSpan.FromSeconds(1)));
            Assert.True(captureReturned.Wait(TimeSpan.FromSeconds(1)));
            Assert.True(captureAccepted);
        }
        finally
        {
            releaseLookupPrefix.Set();
            captureThread.Join(TimeSpan.FromSeconds(1));
        }

        Assert.False(lookupCompletion.Task.IsCompleted);
        Assert.True(handler.IsTranslationInFlight);
        Assert.Equal(0, overlayUpdates);
        Assert.False(handler.TryGetCurrentResolvedTranslation(
            english,
            out _,
            out _,
            out _,
            out _));

        lookupCompletion.TrySetResult(CreateStoredBattleTalkMessage(
            "Alphinaud",
            "Understood.",
            "Entendido."));
        await overlayPublished.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.False(handler.IsTranslationInFlight);
        Assert.Equal(1, overlayUpdates);
        Assert.True(handler.TryGetCurrentResolvedTranslation(
            english,
            out _,
            out var translatedText,
            out _,
            out _));
        Assert.Equal("Entendido.", translatedText);
    }

    /// <summary>
    ///     Ensures a suspended BattleTalk database result for line A cannot
    ///     publish over the newer managed state captured for line B.
    /// </summary>
    [Fact]
    public async Task BattleTalkHandler_StaleDatabaseResult_CannotReplaceNewerManagedState()
    {
        var lookupStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var lookupCompletion = new TaskCompletionSource<BattleTalkMessage?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var overlayUpdates = 0;
        using var handler = CreateBattleTalkHandler(
            CreateTranslationService(new ControlledTranslator()),
            () => overlayUpdates++,
            findBattleTalkMessageAsync: async (_, cancellationToken) =>
            {
                lookupStarted.TrySetResult(true);
                return await lookupCompletion.Task.WaitAsync(cancellationToken);
            });
        var english = new SourceClientLanguage("en", "en");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation(
            "Alphinaud",
            "Line A",
            english,
            out var lineARequestId,
            out var lineAOperation));
        var lineAResolution = handler.ResolveTranslationAsync(
            "Alphinaud",
            "Line A",
            lineARequestId,
            english,
            lineAOperation,
            DialogueHistoryLimits.Default,
            lineAOperation.CancellationToken);
        await lookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.True(handler.TryQueueTranslation(
            "Alphinaud",
            "Line B",
            english,
            out _,
            out _));

        lookupCompletion.TrySetResult(CreateStoredBattleTalkMessage(
            "Alphinaud",
            "Line A",
            "Linha A"));
        await lineAResolution;

        Assert.True(handler.IsTranslationInFlight);
        Assert.Equal(0, overlayUpdates);
        Assert.False(handler.TryGetCurrentResolvedTranslation(
            english,
            out _,
            out _,
            out _,
            out _));
    }

    /// <summary>
    ///     Ensures the first fresh BattleTalk line forwards resolved
    ///     interlocutor hints to a context-aware translator without requiring
    ///     prior turns.
    /// </summary>
    [Fact]
    public async Task BattleTalkHandler_FirstFreshLine_PassesInterlocutorHintsToContextAwareTranslator()
    {
        var translator = new ContextAwareRecordingTranslator();
        using var handler = CreateBattleTalkHandler(
            CreateTranslationService(translator),
            resolveInterlocutorHintsAsync: static (_, _, _, _) =>
                Task.FromResult(CreateInterlocutorHints()));
        var english = new SourceClientLanguage("en", "en");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation("Krile", "Stay close.", english));

        var context = await translator.WaitForDialogueContextAsync();

        Assert.Empty(context.PriorTurns);
        Assert.Equal("Alphinaud", context.AddresseeHint);
        Assert.Equal("male", context.AddresseeGenderHint);
    }

    /// <summary>
    ///     Ensures auxiliary BattleTalk metadata failures fall back to an empty
    ///     hint set without aborting the normal dialogue translation.
    /// </summary>
    [Fact]
    public async Task BattleTalkHandler_InterlocutorResolverFailure_ContinuesWithoutHints()
    {
        var translator = new ContextAwareRecordingTranslator();
        using var handler = CreateBattleTalkHandler(
            CreateTranslationService(translator),
            resolveInterlocutorHintsAsync: static (_, _, _, _) =>
                Task.FromException<DialogueInterlocutorHints>(
                    new InvalidOperationException("Metadata lookup failed.")));
        var english = new SourceClientLanguage("en", "en");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation("Krile", "Stay close.", english));

        var context = await translator.WaitForDialogueContextAsync()
            .WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Null(context.AddresseeHint);
        Assert.Null(context.MetadataProvenance);
    }

    /// <summary>
    ///     Ensures a reusable BattleTalk database row bypasses
    ///     interlocutor-hint resolution entirely.
    /// </summary>
    [Fact]
    public async Task BattleTalkHandler_ReusedDatabaseTranslation_DoesNotResolveInterlocutorHints()
    {
        var resolverCalls = 0;
        var overlayPublished = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = CreateBattleTalkHandler(
            CreateTranslationService(new ControlledTranslator()),
            () => overlayPublished.TrySetResult(true),
            findBattleTalkMessageAsync: static (_, _) =>
                Task.FromResult<BattleTalkMessage?>(CreateStoredBattleTalkMessage(
                    "Krile",
                    "Stay close.",
                    "Fique perto.")),
            resolveInterlocutorHintsAsync: (_, _, _, _) =>
            {
                resolverCalls++;
                return Task.FromResult(CreateInterlocutorHints());
            });
        var english = new SourceClientLanguage("en", "en");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation("Krile", "Stay close.", english));
        await overlayPublished.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(0, resolverCalls);
    }

    /// <summary>
    ///     Ensures a BattleTalk callback completing after source invalidation
    ///     cannot republish stale overlay output.
    /// </summary>
    [Fact]
    public async Task BattleTalkHandler_StaleAsyncCallback_CannotRepublish()
    {
        var translator = new ControlledTranslator();
        var overlayUpdates = 0;
        using var handler = CreateBattleTalkHandler(
            CreateTranslationService(translator),
            () => overlayUpdates++);
        var english = new SourceClientLanguage("en", "en");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation(
            "Alphinaud",
            "Understood.",
            english,
            out var requestId,
            out var sourceOperation));
        var resolution = handler.ResolveTranslationAsync(
            "Alphinaud",
            "Understood.",
            requestId,
            english,
            sourceOperation,
            DialogueHistoryLimits.Default,
            sourceOperation.CancellationToken);
        await translator.WaitForRequestAsync();

        handler.InvalidateStateForSource(
            new SourceClientLanguage("de", "de"));
        translator.Complete("Entendido.");
        await resolution;

        Assert.Equal(0, overlayUpdates);
    }

    /// <summary>
    ///     Ensures a BattleTalk completion captured under one target and
    ///     policy does not persist or publish after the same source rebuilds
    ///     under another full operation scope.
    /// </summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Fact]
    public async Task BattleTalkHandler_TargetAndPolicyChange_RejectsInFlightCompletion()
    {
        var translator = new ControlledTranslator();
        var configuration = new Config
        {
            TranslateBattleTalk = true,
            BattleTalkTranslationDisplayMode =
                JournalTranslationDisplayMode.TooltipTranslation,
            Lang = 81,
            ChosenTransEngine = 0,
            TranslateAlreadyTranslatedTexts = false,
        };
        BattleTalkMessage? persistedMessage = null;
        var overlayUpdates = 0;
        using var handler = CreateBattleTalkHandler(
            CreateTranslationService(translator),
            () => overlayUpdates++,
            configuration,
            insertBattleTalkMessageAsync: (message, _) =>
            {
                persistedMessage = message;
                return Task.FromResult(string.Empty);
            });
        var english = new SourceClientLanguage("en", "en");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation(
            "Alphinaud",
            "Understood.",
            english,
            out var requestId,
            out var sourceOperation));
        var resolution = handler.ResolveTranslationAsync(
            "Alphinaud",
            "Understood.",
            requestId,
            english,
            sourceOperation,
            DialogueHistoryLimits.Default,
            sourceOperation.CancellationToken);
        await translator.WaitForRequestAsync();

        configuration.Lang = 82;
        configuration.ChosenTransEngine = 8;
        configuration.TranslateAlreadyTranslatedTexts = true;
        handler.InvalidateStateForSource(english);
        translator.Complete("Entendido.");
        await resolution;

        Assert.Null(persistedMessage);
        Assert.Equal(0, overlayUpdates);
        Assert.False(handler.TryGetCurrentResolvedTranslation(
            english,
            out _,
            out _,
            out _,
            out _));
    }

    /// <summary>
    ///     Ensures source retirement cancels an in-progress BattleTalk write
    ///     so a result cannot commit after its captured scope has changed.
    /// </summary>
    [Fact]
    public async Task BattleTalkHandler_RetiredScope_CancelsPendingPersistence()
    {
        var translator = new ControlledTranslator();
        var persistenceStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObserved = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = CreateBattleTalkHandler(
            CreateTranslationService(translator),
            insertBattleTalkMessageAsync: async (_, cancellationToken) =>
            {
                persistenceStarted.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    cancellationObserved.TrySetResult(true);
                    throw;
                }

                return string.Empty;
            });
        var english = new SourceClientLanguage("en", "en");
        var german = new SourceClientLanguage("de", "de");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation(
            "Alphinaud",
            "Understood.",
            english,
            out var requestId,
            out var sourceOperation));
        var resolution = handler.ResolveTranslationAsync(
            "Alphinaud",
            "Understood.",
            requestId,
            english,
            sourceOperation,
            DialogueHistoryLimits.Default,
            sourceOperation.CancellationToken);
        await translator.WaitForRequestAsync();
        translator.Complete("Entendido.");
        await persistenceStarted.Task;

        handler.InvalidateStateForSource(german);
        await resolution;

        Assert.True(await cancellationObserved.Task);
    }

    /// <summary>
    ///     Ensures a BattleTalk speaker-name translation failure does not discard
    ///     the translated dialogue body.
    /// </summary>
    [Fact]
    public async Task BattleTalkHandler_SpeakerTranslationFailure_PublishesTranslatedBody()
    {
        var configuration = new Config
        {
            TranslateBattleTalk = true,
            BattleTalkTranslationDisplayMode =
                JournalTranslationDisplayMode.TooltipTranslation,
            TranslateBattleTalkNpcNames = true,
            Lang = 81,
        };
        BattleTalkMessage? insertedMessage = null;
        var overlayPublished = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = CreateBattleTalkHandler(
            CreateTranslationService(new BodySuccessSpeakerFailureTranslator()),
            () => overlayPublished.TrySetResult(true),
            configuration,
            insertBattleTalkMessageAsync: (message, _) =>
            {
                insertedMessage = message;
                return Task.FromResult(string.Empty);
            });
        var english = new SourceClientLanguage("en", "en");

        handler.InvalidateStateForSource(english);
        Assert.True(handler.TryQueueTranslation(
            "Alphinaud",
            "Understood.",
            english));

        await overlayPublished.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.NotNull(insertedMessage);
        Assert.Equal("Entendido.", insertedMessage.TranslatedBattleTalkMessage);
        Assert.Equal(string.Empty, insertedMessage.TranslatedSenderName);
        Assert.True(handler.TryGetCurrentResolvedTranslation(
            english,
            out var translatedName,
            out var translatedText,
            out _,
            out _));
        Assert.Equal(string.Empty, translatedName);
        Assert.Equal("Entendido.", translatedText);
    }

    /// <summary>A worker that starts after the next line arrives must skip the database lookup.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupersededBeforeWorkerStarts_SkipsLookupAndLeavesNewRequestPending(bool battle)
    {
        var source = new SourceClientLanguage("en", "en");
        var lookups = 0;
        var service = CreateTranslationService(new ControlledTranslator());
        using var talk = CreateTalkHandler(service, findTalkMessageAsync: (_, _) =>
        {
            lookups++;
            return Task.FromResult<TalkMessage?>(CreateStoredTalkMessage("Guard", "Line A", "Linha A"));
        });
        using var battleTalk = CreateBattleTalkHandler(service, findBattleTalkMessageAsync: (_, _) =>
        {
            lookups++;
            return Task.FromResult<BattleTalkMessage?>(CreateStoredBattleTalkMessage("Guard", "Line A", "Linha A"));
        });
        talk.InvalidateStateForSource(source);
        battleTalk.InvalidateStateForSource(source);
        Assert.True(battle
            ? battleTalk.TryQueueTranslation("Guard", "Line A", source, out var id, out var operation)
            : talk.TryQueueTranslation("Guard", "Line A", source, out id, out operation));
        Assert.True(battle
            ? battleTalk.TryQueueTranslation("Guard", "Line B", source, out _, out _)
            : talk.TryQueueTranslation("Guard", "Line B", source, out _, out _));

        await (battle
            ? battleTalk.ResolveTranslationAsync("Guard", "Line A", id, source, operation,
                DialogueHistoryLimits.Default, operation.CancellationToken)
            : talk.ResolveTranslationAsync("Guard", "Line A", id, source, operation,
                DialogueHistoryLimits.Default, operation.CancellationToken));

        Assert.Equal(0, lookups);
        Assert.True(battle ? battleTalk.IsTranslationInFlight : talk.IsTranslationInFlight);
    }

    /// <summary>Advancing a live line cancels its provider or Google reviewer, while a repaint keeps it alive.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SupersededDialogue_CancelsOnlyPreviousProviderAndPublishesNewLine(bool battle, bool review)
    {
        var source = new SourceClientLanguage("en", "en");
        var engine = (int)(review ? PluginEntry.TransEngines.Google : PluginEntry.TransEngines.ChatGPT);
        var config = new Config
        {
            Lang = 81,
            ChosenTransEngine = engine,
            TranslateTalk = true,
            TranslateBattleTalk = true,
            TalkTranslationDisplayMode = JournalTranslationDisplayMode.TooltipTranslation,
            BattleTalkTranslationDisplayMode = JournalTranslationDisplayMode.TooltipTranslation,
        };
        var first = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<StructuredDialogueTranslationResponse?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new ContextAwareRecordingTranslator
        {
            RespondAsync = token =>
            {
                if (!first.TrySetResult(token))
                {
                    second.TrySetResult(token);
                }

                return reply.Task.WaitAsync(token);
            },
        };
        ITranslator primary = review ? new GoogleDraftTranslator() : provider;
        var service = new TranslationService(static text => text, primary, engine,
            translatorResolver: _ => new TranslationService.TranslatorResolution(engine, primary)
            {
                Reviewer = review ? provider : null,
            });
        StructuredDialogueGlossaryStore.ResetForTests((_, _) => Task.FromResult(
            new StructuredDialogueGlossaryLoadResult(true,
                [new StructuredDialogueGlossaryEntry("close", "perto", null, "en", "pt-BR")], 0, null)));
        try
        {
            if (review)
            {
                Assert.True(await StructuredDialogueGlossaryStore.RefreshAsync("review.json", CancellationToken.None));
            }

            using var talk = CreateTalkHandler(service, configuration: config,
                publishOverlay: (_, text, _) => published.TrySetResult(text));
            using var battleTalk = CreateBattleTalkHandler(service, configuration: config,
                publishOverlay: (_, text, _) => published.TrySetResult(text));
            talk.InvalidateStateForSource(source);
            battleTalk.InvalidateStateForSource(source);

            Assert.True(Queue("Stay close."));
            var previous = await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var registration = previous.Register(() => cancelled.TrySetResult());
            var context = await provider.WaitForDialogueContextAsync();
            Assert.Equal(review ? "Permaneça junto." : null, context.Draft);
            Assert.False(Queue("Stay close."));
            Assert.False(previous.IsCancellationRequested);

            Assert.True(Queue("Stay close. Now!"));
            // A missed cancellation must fail before the reviewer's own five-second timeout.
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var current = await second.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(current.IsCancellationRequested);
            Assert.True(battle ? battleTalk.IsTranslationInFlight : talk.IsTranslationInFlight);
            Assert.False(published.Task.IsCompleted);
            reply.SetResult(new StructuredDialogueTranslationResponse(string.Empty, "Fique perto, agora!"));

            Assert.Equal("Fique perto, agora!", await published.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(battle
                ? battleTalk.TryGetCurrentResolvedTranslation(source, out _, out _, out _, out var replacement)
                : talk.TryGetCurrentResolvedTranslation(source, out _, out _, out _, out replacement));
            Assert.Equal("Fique perto, agora!", replacement);
            Assert.Equal(2, provider.Calls);

            bool Queue(string line) => battle
                ? battleTalk.TryQueueTranslation("Guard", line, source)
                : talk.TryQueueTranslation("Guard", line, source);
        }
        finally
        {
            reply.TrySetResult(null);
            StructuredDialogueGlossaryStore.ResetForTests();
        }
    }

    /// <summary>Direct engines skip actor metadata and recover lost delimiters only for the current line.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task NamedDialogue_SkipsUnusedHintsAndRecoversOnlyCurrentLine(bool battle, bool advance)
    {
        var config = new Config
        {
            Lang = 81,
            TranslateTalkNpcNames = true,
            TranslateBattleTalkNpcNames = true,
        };
        var translator = new ControlledTranslator();
        var service = CreateTranslationService(translator);
        var source = new SourceClientLanguage("en", "en");
        var metadataCalls = 0;
        var updates = 0;
        using var talk = CreateTalkHandler(service, () => updates++, configuration: config,
            resolveInterlocutorHintsAsync: ResolveHints);
        using var battleTalk = CreateBattleTalkHandler(service, () => updates++, configuration: config,
            resolveInterlocutorHintsAsync: ResolveHints);
        talk.InvalidateStateForSource(source);
        battleTalk.InvalidateStateForSource(source);
        Assert.True(battle
            ? battleTalk.TryQueueTranslation("Guard", "Stay close.", source, out var id, out var operation)
            : talk.TryQueueTranslation("Guard", "Stay close.", source, out id, out operation));
        var pending = battle
            ? battleTalk.ResolveTranslationAsync("Guard", "Stay close.", id, source, operation,
                DialogueHistoryLimits.Default, operation.CancellationToken)
            : talk.ResolveTranslationAsync("Guard", "Stay close.", id, source, operation,
                DialogueHistoryLimits.Default, operation.CancellationToken);
        await translator.WaitForRequestAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var nextLine = advance ? "Go." : "Stay close.";
        Assert.Equal(advance, battle
            ? battleTalk.TryQueueTranslation("Guard", nextLine, source, out _, out _)
            : talk.TryQueueTranslation("Guard", nextLine, source, out _, out _));
        translator.Complete("Resposta sem separadores.");
        await pending.WaitAsync(TimeSpan.FromSeconds(5));

        const string Combined = "0|Guard|1|Stay close.";
        Assert.Equal(advance ? new[] { Combined } : new[] { Combined, "Stay close." }, translator.Requests);
        Assert.Equal(0, metadataCalls);
        Assert.Empty(DialogueTranslationSessionStore.GetSnapshots());
        Assert.Equal(advance ? 0 : 1, updates);
        Assert.Equal(advance, battle ? battleTalk.IsTranslationInFlight : talk.IsTranslationInFlight);

        Task<DialogueInterlocutorHints> ResolveHints(
            string name, string text, SourceClientLanguage language, CancellationToken cancellationToken)
        {
            metadataCalls++;
            return Task.FromResult(CreateInterlocutorHints());
        }
    }

    /// <summary>A new line in the same scope must preserve an admitted write without publishing the old result.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupersededDialogue_PreservesPendingWriteWithoutPublishingOldLine(bool battle)
    {
        var source = new SourceClientLanguage("en", "en");
        var service = CreateTranslationService(new GoogleDraftTranslator());
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var committed = new List<string?>();
        var updates = 0;
        using var talk = CreateTalkHandler(service, () => updates++,
            insertTalkMessageWithCancellationAsync: (row, token) => InsertAsync(row.TranslatedTalkMessage, token));
        using var battleTalk = CreateBattleTalkHandler(service, () => updates++,
            insertBattleTalkMessageAsync: (row, token) => InsertAsync(row.TranslatedBattleTalkMessage, token));
        talk.InvalidateStateForSource(source);
        battleTalk.InvalidateStateForSource(source);
        Assert.True(battle
            ? battleTalk.TryQueueTranslation("Guard", "Stay close.", source, out var id, out var operation)
            : talk.TryQueueTranslation("Guard", "Stay close.", source, out id, out operation));
        var pending = battle
            ? battleTalk.ResolveTranslationAsync("Guard", "Stay close.", id, source, operation,
                DialogueHistoryLimits.Default, operation.CancellationToken)
            : talk.ResolveTranslationAsync("Guard", "Stay close.", id, source, operation,
                DialogueHistoryLimits.Default, operation.CancellationToken);
        var writeToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(battle
            ? battleTalk.TryQueueTranslation("Guard", "Go now.", source, out _, out _)
            : talk.TryQueueTranslation("Guard", "Go now.", source, out _, out _));
        Assert.False(writeToken.IsCancellationRequested);
        release.SetResult();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("Permaneça junto.", Assert.Single(committed));
        Assert.Equal(0, updates);
        Assert.True(battle ? battleTalk.IsTranslationInFlight : talk.IsTranslationInFlight);
        Assert.False(battle
            ? battleTalk.TryGetCurrentResolvedTranslation(source, out _, out _, out _, out _)
            : talk.TryGetCurrentResolvedTranslation(source, out _, out _, out _, out _));

        async Task<string> InsertAsync(string? text, CancellationToken token)
        {
            started.SetResult(token);
            await release.Task.WaitAsync(token);
            committed.Add(text);
            return string.Empty;
        }
    }

    /// <summary>Replays two cached lines on one framework, with each possible callback order.</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task QueuedPublication_OnlyCurrentLineReachesOverlayAndNativeState(
        bool battle, bool swap, bool newestFirst)
    {
        var mode = swap
            ? JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips
            : JournalTranslationDisplayMode.TooltipTranslation;
        var config = new Config
        {
            Lang = 81,
            TranslateTalk = true,
            TranslateBattleTalk = true,
            TalkTranslationDisplayMode = mode,
            BattleTalkTranslationDisplayMode = mode,
        };
        var queued = System.Threading.Channels.Channel.CreateUnbounded<Action>();
        var overlay = new List<string>();
        var service = CreateTranslationService(new ControlledTranslator());
        using var talk = CreateTalkHandler(service, configuration: config,
            findTalkMessageAsync: (row, _) => Task.FromResult<TalkMessage?>(
                CreateStoredTalkMessage("Guard", row.OriginalTalkMessage!, "PT " + row.OriginalTalkMessage)),
            dispatchFramework: DispatchAsync,
            publishOverlay: (_, text, _) => overlay.Add(text));
        using var battleTalk = CreateBattleTalkHandler(service, configuration: config,
            findBattleTalkMessageAsync: (row, _) => Task.FromResult<BattleTalkMessage?>(
                CreateStoredBattleTalkMessage("Guard", row.OriginalBattleTalkMessage!, "PT " + row.OriginalBattleTalkMessage)),
            dispatchFramework: DispatchAsync,
            publishOverlay: (_, text, _) => overlay.Add(text));
        var source = new SourceClientLanguage("en", "en");
        talk.InvalidateStateForSource(source);
        battleTalk.InvalidateStateForSource(source);

        var resolutionA = ResolveAsync("Line A");
        var publishA = await queued.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        var resolutionB = ResolveAsync("Line B");
        var publishB = await queued.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(overlay);
        Assert.True(battle ? battleTalk.IsTranslationInFlight : talk.IsTranslationInFlight);
        if (newestFirst)
        {
            publishB();
            publishA();
        }
        else
        {
            publishA();
            Assert.Empty(overlay);
            Assert.True(battle ? battleTalk.IsTranslationInFlight : talk.IsTranslationInFlight);
            publishB();
        }

        await Task.WhenAll(resolutionA, resolutionB).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(swap ? "Line B" : "PT Line B", Assert.Single(overlay));
        Assert.True(battle
            ? battleTalk.TryGetCurrentResolvedTranslation(source, out _, out _, out _, out var replacement)
            : talk.TryGetCurrentResolvedTranslation(source, out _, out _, out _, out replacement));
        Assert.Equal("PT Line B", replacement);

        Task DispatchAsync(Action publish, CancellationToken token)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            queued.Writer.TryWrite(() =>
            {
                publish();
                done.SetResult();
            });
            return done.Task.WaitAsync(token);
        }

        Task ResolveAsync(string line)
        {
            Assert.True(battle
                ? battleTalk.TryQueueTranslation("Guard", line, source, out var id, out var operation)
                : talk.TryQueueTranslation("Guard", line, source, out id, out operation));
            return battle
                ? battleTalk.ResolveTranslationAsync("Guard", line, id, source, operation,
                    DialogueHistoryLimits.Default, operation.CancellationToken)
                : talk.ResolveTranslationAsync("Guard", line, id, source, operation,
                    DialogueHistoryLimits.Default, operation.CancellationToken);
        }
    }

    /// <summary>Reviews cached and fresh drafts once without replacing the Google row or the speaker.</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    public async Task DialogueReview_DisplaysGlossaryTextAndKeepsPrimarySpeakerAndDraft(
        bool battle, bool cached, bool clearBeforePublish)
    {
        const string original = "Stay close.";
        const string draft = "Permaneça junto.";
        var source = new SourceClientLanguage("en", "en");
        var config = new Config
        {
            Lang = 81,
            TranslateTalk = true,
            TranslateBattleTalk = true,
            TranslateTalkNpcNames = true,
            TranslateBattleTalkNpcNames = true,
            TalkTranslationDisplayMode = JournalTranslationDisplayMode.TooltipTranslation,
            BattleTalkTranslationDisplayMode = JournalTranslationDisplayMode.TooltipTranslation,
        };
        var google = new GoogleDraftTranslator();
        var reviewer = new ContextAwareRecordingTranslator();
        var service = new TranslationService(static text => text, google,
            translatorResolver: _ => new TranslationService.TranslatorResolution(
                (int)PluginEntry.TransEngines.Google, google) { Reviewer = reviewer });
        var storedTalk = CreateStoredTalkMessage("Guard", original, draft);
        var storedBattleTalk = CreateStoredBattleTalkMessage("Guard", original, draft);
        storedTalk.TranslatedSenderName = storedBattleTalk.TranslatedSenderName = "Vigia";
        var inserts = new List<string?>();
        var visible = new List<(string Name, string Text)>();
        StructuredDialogueGlossaryStore.ResetForTests((_, _) => Task.FromResult(
            new StructuredDialogueGlossaryLoadResult(true,
                [new StructuredDialogueGlossaryEntry("close", "perto", null, "en", "pt-BR")], 0, null)));
        try
        {
            Assert.True(await StructuredDialogueGlossaryStore.RefreshAsync("review.json", CancellationToken.None));
            using var talk = CreateTalkHandler(service, configuration: config,
                findTalkMessageAsync: (_, _) => Task.FromResult(cached ? storedTalk : null),
                insertTalkMessageAsync: row =>
                {
                    inserts.Add(row.TranslatedTalkMessage);
                    return Task.FromResult(string.Empty);
                },
                dispatchFramework: PublishAsync,
                publishOverlay: (name, text, _) => visible.Add((name, text)));
            using var battleTalk = CreateBattleTalkHandler(service, configuration: config,
                findBattleTalkMessageAsync: (_, _) => Task.FromResult(cached ? storedBattleTalk : null),
                insertBattleTalkMessageAsync: (row, _) =>
                {
                    inserts.Add(row.TranslatedBattleTalkMessage);
                    return Task.FromResult(string.Empty);
                },
                dispatchFramework: PublishAsync,
                publishOverlay: (name, text, _) => visible.Add((name, text)));
            talk.InvalidateStateForSource(source);
            battleTalk.InvalidateStateForSource(source);
            Assert.True(battle
                ? battleTalk.TryQueueTranslation("Guard", original, source, out var id, out var operation)
                : talk.TryQueueTranslation("Guard", original, source, out id, out operation));

            await (battle
                ? battleTalk.ResolveTranslationAsync("Guard", original, id, source, operation,
                    DialogueHistoryLimits.Default, operation.CancellationToken)
                : talk.ResolveTranslationAsync("Guard", original, id, source, operation,
                    DialogueHistoryLimits.Default, operation.CancellationToken));

            var expectedText = clearBeforePublish ? draft : "Fique perto.";
            Assert.Equal(("Vigia", expectedText), Assert.Single(visible));
            Assert.True(battle
                ? battleTalk.TryGetCurrentResolvedTranslation(source, out _, out _, out _, out var replacement)
                : talk.TryGetCurrentResolvedTranslation(source, out _, out _, out _, out replacement));
            Assert.Equal(expectedText, replacement);
            Assert.False(battle
                ? battleTalk.TryQueueTranslation("Guard", original, source)
                : talk.TryQueueTranslation("Guard", original, source));
            Assert.Equal(cached ? 0 : 1, google.Calls);
            Assert.Equal(1, reviewer.Calls);
            var review = await reviewer.WaitForDialogueContextAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(draft, review.Draft);
            Assert.Equal(new StructuredDialogueGlossaryEntry("close", "perto", null, "en", "pt-BR"),
                Assert.Single(review.Glossary!));
            if (cached)
            {
                Assert.Empty(inserts);
                Assert.Equal(draft, battle ? storedBattleTalk.TranslatedBattleTalkMessage : storedTalk.TranslatedTalkMessage);
            }
            else
            {
                Assert.Equal(draft, Assert.Single(inserts));
            }
        }
        finally
        {
            StructuredDialogueGlossaryStore.ResetForTests();
        }

        Task PublishAsync(Action publish, CancellationToken token)
        {
            if (clearBeforePublish)
            {
                StructuredDialogueGlossaryStore.Clear();
            }

            return DispatchInlineAsync(publish, token);
        }
    }

    /// <summary>Only Google drafts may be sent to the reviewer, including after a second database lookup.</summary>
    [Theory]
    [InlineData(false, false, null)]
    [InlineData(false, true, (int)PluginEntry.TransEngines.Deepl)]
    [InlineData(true, false, (int)PluginEntry.TransEngines.ChatGPT)]
    public async Task DialogueReview_SkipsRowsOfOtherOrUnknownOrigin(bool battle, bool lateHit, int? engine)
    {
        const string original = "Stay close.";
        const string stored = "Permaneça junto.";
        var source = new SourceClientLanguage("en", "en");
        var google = new GoogleDraftTranslator();
        var reviewer = new ContextAwareRecordingTranslator();
        var service = new TranslationService(static text => text, google,
            translatorResolver: _ => new TranslationService.TranslatorResolution(
                (int)PluginEntry.TransEngines.Google, google) { Reviewer = reviewer });
        var row = CreateStoredTalkMessage("Guard", original, stored);
        var battleRow = CreateStoredBattleTalkMessage("Guard", original, stored);
        row.TranslationEngine = battleRow.TranslationEngine = engine;
        var config = new Config { Lang = 81, TranslateTalk = true, TranslateBattleTalk = true };
        var lookups = 0;
        StructuredDialogueGlossaryStore.ResetForTests((_, _) => Task.FromResult(
            new StructuredDialogueGlossaryLoadResult(true,
                [new StructuredDialogueGlossaryEntry("close", "perto", null, "en", "pt-BR")], 0, null)));
        try
        {
            Assert.True(await StructuredDialogueGlossaryStore.RefreshAsync("review.json", CancellationToken.None));
            using var talk = CreateTalkHandler(service, configuration: config,
                findTalkMessageAsync: (_, _) => Task.FromResult(lateHit && ++lookups == 1 ? null : row));
            using var battleTalk = CreateBattleTalkHandler(service, configuration: config,
                findBattleTalkMessageAsync: (_, _) => Task.FromResult<BattleTalkMessage?>(battleRow));
            talk.InvalidateStateForSource(source);
            battleTalk.InvalidateStateForSource(source);
            Assert.True(battle
                ? battleTalk.TryQueueTranslation("Guard", original, source, out var id, out var operation)
                : talk.TryQueueTranslation("Guard", original, source, out id, out operation));
            await (battle
                ? battleTalk.ResolveTranslationAsync("Guard", original, id, source, operation,
                    DialogueHistoryLimits.Default, operation.CancellationToken)
                : talk.ResolveTranslationAsync("Guard", original, id, source, operation,
                    DialogueHistoryLimits.Default, operation.CancellationToken));

            Assert.True(battle
                ? battleTalk.TryGetCurrentResolvedTranslation(source, out _, out var text, out _, out _)
                : talk.TryGetCurrentResolvedTranslation(source, out _, out text, out _, out _));
            Assert.Equal(stored, text);
            Assert.Equal(lateHit ? 1 : 0, google.Calls);
            Assert.Equal(0, reviewer.Calls);
        }
        finally
        {
            StructuredDialogueGlossaryStore.ResetForTests();
        }
    }

    /// <summary>Refreshing a failed Talk line cannot resend it until the visible source changes.</summary>
    [Fact]
    public async Task TalkHandler_NetworkFailure_SuppressesRepeatedRefreshUntilLineChanges()
    {
        var translator = new ControlledTranslator();
        var source = new SourceClientLanguage("en", "en");
        using var talk = CreateTalkHandler(CreateTranslationService(translator));
        talk.InvalidateStateForSource(source);
        Assert.True(talk.TryQueueTranslation("Guard", "Stay close.", source, out var id, out var operation));
        var pending = talk.ResolveTranslationAsync("Guard", "Stay close.", id, source, operation,
            DialogueHistoryLimits.Default, operation.CancellationToken);
        await translator.WaitForRequestAsync().WaitAsync(TimeSpan.FromSeconds(5));
        translator.Fail(new HttpRequestException("Offline"));
        await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(talk.IsTranslationInFlight);
        Assert.False(talk.TryGetCurrentResolvedTranslation(source, out _, out _, out _, out _));
        Assert.False(talk.TryQueueTranslation("Guard", "Stay close.", source, out _, out _));
        Assert.True(talk.TryQueueTranslation("Guard", "Go.", source, out _, out _));
        Assert.Single(translator.Requests);
    }

    /// <summary>Failed or echoed dialogue must not reach storage, native layout or repeated frame requests.</summary>
    [Theory]
    [InlineData(false, GoogleTranslator.V2NoTranslationMarker)]
    [InlineData(false, "Stay close.")]
    [InlineData(true, GoogleTranslator.V2NoTranslationMarker)]
    [InlineData(true, "Stay close.")]
    public async Task DialogueRejection_KeepsOriginalAndSuppressesRepaint(bool battle, string response)
    {
        var translator = new ControlledTranslator();
        translator.Complete(response);
        var source = new SourceClientLanguage("en", "en");
        var original = response == GoogleTranslator.V2NoTranslationMarker ? "Stay  close." : "Stay close.";
        var service = new TranslationService(static text => text.Replace("  ", " "), translator);
        var config = new Config { Lang = 81, TranslateTalk = true, TranslateBattleTalk = true };
        var writes = 0;
        using var talk = CreateTalkHandler(service, configuration: config,
            insertTalkMessageAsync: _ => Task.FromResult((++writes).ToString()));
        using var battleTalk = CreateBattleTalkHandler(service, configuration: config,
            insertBattleTalkMessageAsync: (_, _) => Task.FromResult((++writes).ToString()));
        talk.InvalidateStateForSource(source);
        battleTalk.InvalidateStateForSource(source);
        Assert.True(battle
            ? battleTalk.TryQueueTranslation("Guard", original, source, out var id, out var operation)
            : talk.TryQueueTranslation("Guard", original, source, out id, out operation));
        await (battle
            ? battleTalk.ResolveTranslationAsync("Guard", original, id, source, operation,
                DialogueHistoryLimits.Default, operation.CancellationToken)
            : talk.ResolveTranslationAsync("Guard", original, id, source, operation,
                DialogueHistoryLimits.Default, operation.CancellationToken));

        Assert.False(battle
            ? battleTalk.TryGetCurrentResolvedTranslation(source, out _, out _, out _, out _)
            : talk.TryGetCurrentResolvedTranslation(source, out _, out _, out _, out _));
        Assert.Equal(0, writes);
        Assert.False(battle
            ? battleTalk.TryQueueTranslation("Guard", original, source, out _, out _)
            : talk.TryQueueTranslation("Guard", original, source, out _, out _));
        Assert.True(battle
            ? battleTalk.TryQueueTranslation("Guard", "Go.", source, out _, out _)
            : talk.TryQueueTranslation("Guard", "Go.", source, out _, out _));
    }

    /// <summary>The recommended native Talk preset accepts a translated line with an unchanged proper name.</summary>
    [Fact]
    public async Task TalkHandler_RecommendedBrazilianPortuguese_PublishesAndStoresOneFreshPair()
    {
        const string Original = "Your presence is ever heartening.";
        const string Translation = "Sua presença é sempre reconfortante.";
        var config = new Config { Lang = 81 };
        RecommendedTranslationSetup.Apply(config);
        Assert.True(config.TranslateTalk);
        Assert.Equal(JournalTranslationDisplayMode.NativeUiTranslation, config.TalkTranslationDisplayMode);
        Assert.Equal((int)PluginEntry.TransEngines.Google, config.ChosenTransEngine);
        Assert.Equal(2, config.GoogleTranslateVersion);

        var translator = new ControlledTranslator();
        translator.Complete("0|Tsubame|1|" + Translation);
        var writes = new List<TalkMessage>();
        using var talk = CreateTalkHandler(CreateTranslationService(translator), configuration: config,
            insertTalkMessageAsync: message =>
            {
                writes.Add(message);
                return Task.FromResult(string.Empty);
            });
        var source = new SourceClientLanguage("en", "en");
        talk.InvalidateStateForSource(source);
        Assert.True(talk.TryQueueTranslation("Tsubame", Original, source, out var id, out var operation));
        await talk.ResolveTranslationAsync("Tsubame", Original, id, source, operation,
            DialogueHistoryLimits.Default, operation.CancellationToken);

        Assert.Equal("0|Tsubame|1|" + Original, Assert.Single(translator.Requests));
        Assert.True(talk.TryGetCurrentResolvedTranslation(
            source, out var name, out var body, out var nativeName, out var nativeBody));
        Assert.Equal(("Tsubame", Translation), (name, body));
        Assert.Equal(("Tsubame", Translation), (nativeName, nativeBody));
        var row = Assert.Single(writes);
        Assert.Equal("pt-BR", row.TranslationLang);
        Assert.Equal(("Tsubame", Translation), (row.TranslatedSenderName, row.TranslatedTalkMessage));
        Assert.False(talk.TryQueueTranslation("Tsubame", Original, source, out _, out _));
    }

    /// <summary>Recovers a Brazilian Portuguese row saved while Google was translating a named line.</summary>
    /// <param name="battle">Whether the visible line belongs to BattleTalk.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DialogueRejection_RecommendedBrazilianPortuguese_ReusesLateDatabaseTranslation(bool battle)
    {
        const string Original = "Stay near the gate.";
        const string Translation = "Fique perto do portão.";
        var config = new Config { Lang = 81 };
        RecommendedTranslationSetup.Apply(config);
        Assert.Equal((int)PluginEntry.TransEngines.Google, config.ChosenTransEngine);
        Assert.Equal(2, config.GoogleTranslateVersion);
        Assert.Equal(JournalTranslationDisplayMode.NativeUiTranslation,
            battle ? config.BattleTalkTranslationDisplayMode : config.TalkTranslationDisplayMode);

        var translator = new ControlledTranslator();
        var service = CreateTranslationService(translator);
        var source = new SourceClientLanguage("en", "en");
        TalkMessage? storedTalk = null;
        BattleTalkMessage? storedBattle = null;
        var writes = 0;
        using var talk = CreateTalkHandler(service, configuration: config,
            findTalkMessageAsync: (_, _) => Task.FromResult(storedTalk),
            insertTalkMessageAsync: _ => Task.FromResult((++writes).ToString()));
        using var battleTalk = CreateBattleTalkHandler(service, configuration: config,
            findBattleTalkMessageAsync: (_, _) => Task.FromResult(storedBattle),
            insertBattleTalkMessageAsync: (_, _) => Task.FromResult((++writes).ToString()));
        talk.InvalidateStateForSource(source);
        battleTalk.InvalidateStateForSource(source);
        Assert.True(battle
            ? battleTalk.TryQueueTranslation("Guard", Original, source, out var id, out var operation)
            : talk.TryQueueTranslation("Guard", Original, source, out id, out operation));
        Assert.Equal("pt-BR", operation.Scope!.Value.TargetLanguageCode);
        var pending = battle
            ? battleTalk.ResolveTranslationAsync("Guard", Original, id, source, operation,
                DialogueHistoryLimits.Default, operation.CancellationToken)
            : talk.ResolveTranslationAsync("Guard", Original, id, source, operation,
                DialogueHistoryLimits.Default, operation.CancellationToken);

        await translator.WaitForRequestAsync().WaitAsync(TimeSpan.FromSeconds(5));
        storedTalk = CreateStoredTalkMessage("Guard", Original, Translation);
        storedBattle = CreateStoredBattleTalkMessage("Guard", Original, Translation);
        storedTalk.TranslatedSenderName = "Guarda";
        storedBattle.TranslatedSenderName = "Guarda";
        translator.Complete(GoogleTranslator.V2NoTranslationMarker);
        await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(battle
            ? battleTalk.TryGetCurrentResolvedTranslation(
                source, out var name, out var text, out var nativeName, out var nativeText)
            : talk.TryGetCurrentResolvedTranslation(source, out name, out text, out nativeName, out nativeText));
        Assert.Equal(("Guarda", Translation), (name, text));
        Assert.Equal(("Guarda", Translation), (nativeName, nativeText));
        Assert.Equal(0, writes);
        Assert.False(battle
            ? battleTalk.TryQueueTranslation("Guard", Original, source, out _, out _)
            : talk.TryQueueTranslation("Guard", Original, source, out _, out _));
    }

    /// <summary>Checks both published fields and the provider call count for a fresh managed dialogue capture.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task FreshDialogue_PublishesConfiguredSpeakerAndBodyFromOneCall(bool battle, bool translateNames)
    {
        var config = new Config
        {
            Lang = 81,
            ChosenTransEngine = (int)PluginEntry.TransEngines.ChatGPT,
            TranslateTalk = true,
            TranslateBattleTalk = true,
            TranslateTalkNpcNames = translateNames,
            TranslateBattleTalkNpcNames = translateNames,
            TalkTranslationDisplayMode = JournalTranslationDisplayMode.TooltipTranslation,
            BattleTalkTranslationDisplayMode = JournalTranslationDisplayMode.TooltipTranslation,
        };
        var translator = new ContextAwareRecordingTranslator();
        var service = new TranslationService(static text => text, translator, config.ChosenTransEngine);
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var talk = CreateTalkHandler(service, () => published.TrySetResult(), configuration: config);
        using var battleTalk = CreateBattleTalkHandler(service, () => published.TrySetResult(), config);
        var source = new SourceClientLanguage("en", "en");
        talk.InvalidateStateForSource(source);
        battleTalk.InvalidateStateForSource(source);

        Assert.True(battle
            ? battleTalk.TryQueueTranslation("Guard", "Stay close.", source)
            : talk.TryQueueTranslation("Guard", "Stay close.", source));
        await published.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(battle
            ? battleTalk.TryGetCurrentResolvedTranslation(source, out var name, out var line, out _, out _)
            : talk.TryGetCurrentResolvedTranslation(source, out name, out line, out _, out _));
        Assert.Equal("Fique perto.", line);
        Assert.Equal(translateNames ? "Guarda" : string.Empty, name);
        Assert.Equal(1, translator.Calls);
    }

    /// <summary>Both handlers use the queued dialogue route and settings even across an awaited lookup.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task QueuedDialogue_UsesCapturedEffectiveEngineLimits(bool battle, bool configuredOverride)
    {
        var primary = (int)PluginEntry.TransEngines.ChatGPT;
        var dedicated = (int)PluginEntry.TransEngines.DeepSeek;
        var config = new Config
        {
            Lang = 81,
            ChosenTransEngine = primary,
            UseDialogueLlmOverride = true,
            DialogueLlmEngine = dedicated,
            DeepSeekTranslatorApiKey = configuredOverride ? "synthetic" : string.Empty,
        };
        config.SetDialogueHistoryLimits(primary, new DialogueHistoryLimits { MaxPriorTurns = 0 });
        config.SetDialogueHistoryLimits(dedicated, new DialogueHistoryLimits { MaxPriorTurns = 1 });
        var translator = new ContextAwareRecordingTranslator();
        var service = new TranslationService(
            static text => text, translator, translationEngine: primary,
            translatorResolver: group => new TranslationService.TranslatorResolution(
                (int)LlmSurfaceGroupRoutingPolicy.ResolveEngine(config, group), translator));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var talk = CreateTalkHandler(service, configuration: config, findTalkMessageAsync: async (_, ct) =>
        {
            started.TrySetResult();
            await resume.Task.WaitAsync(ct);
            return null;
        });
        using var battleTalk = CreateBattleTalkHandler(service, configuration: config, findBattleTalkMessageAsync: async (_, ct) =>
        {
            started.TrySetResult();
            await resume.Task.WaitAsync(ct);
            return null;
        });
        var source = new SourceClientLanguage("en", "en");
        talk.InvalidateStateForSource(source);
        battleTalk.InvalidateStateForSource(source);
        var session = battle ? battleTalk.BuildDialogueSessionKey("Krile", source) : talk.BuildDialogueSessionKey("Krile", source);
        foreach (var line in new[] { "Old", "Recent" })
        {
            DialogueTranslationSessionStore.BuildContext(
                battle ? "_BattleTalk" : "Talk", session, "Krile", line, 3, TimeSpan.FromSeconds(30));
        }

        Assert.True(battle
            ? battleTalk.TryQueueTranslation("Krile", "Now", source)
            : talk.TryQueueTranslation("Krile", "Now", source));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        config.SetDialogueHistoryLimits(primary, DialogueHistoryLimits.Default);
        config.SetDialogueHistoryLimits(dedicated, DialogueHistoryLimits.Default);
        resume.SetResult();

        var captured = await translator.WaitForDialogueContextAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Krile", captured.SpeakerName);
        Assert.Equal(configuredOverride ? new[] { "Recent" } : Array.Empty<string>(),
            captured.PriorTurns.Select(turn => turn.SourceText));
    }

    /// <summary>Executes a publication immediately for tests that do not delay the host callback.</summary>
    private static Task DispatchInlineAsync(Action publish, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        publish();
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Creates a Talk handler with native-free publication delegates.
    /// </summary>
    /// <param name="translationService">The translation service.</param>
    /// <param name="updateOverlay">The overlay publication callback.</param>
    /// <param name="clearOverlay">The overlay clear callback.</param>
    /// <param name="dispatchFramework">Controls when host callbacks run.</param>
    /// <param name="publishOverlay">Receives the actual published dialogue fields.</param>
    /// <returns>The configured handler.</returns>
    private static TalkHandler CreateTalkHandler(
        TranslationService translationService,
        Action? updateOverlay = null,
        Action? clearOverlay = null,
        Config? configuration = null,
        Func<TalkMessage, Task<string>>? insertTalkMessageAsync = null,
        Func<TalkMessage, CancellationToken, Task<string>>?
            insertTalkMessageWithCancellationAsync = null,
        Func<TalkMessage, CancellationToken, Task<TalkMessage?>>?
            findTalkMessageAsync = null,
        Func<string, string, SourceClientLanguage, CancellationToken,
            Task<DialogueInterlocutorHints>>? resolveInterlocutorHintsAsync = null,
        Func<Action, CancellationToken, Task>? dispatchFramework = null,
        Action<string, string, string>? publishOverlay = null)
    {
        return new TalkHandler(
            configuration ?? new Config
            {
                TranslateTalk = true,
                TalkTranslationDisplayMode =
                    JournalTranslationDisplayMode.TooltipTranslation,
                Lang = 81,
            },
            translationService,
            findTalkMessageAsync ??
            (static (_, _) => Task.FromResult<TalkMessage?>(null)),
            insertTalkMessageWithCancellationAsync ??
            ((message, _) => insertTalkMessageAsync?.Invoke(message) ??
                             Task.FromResult(string.Empty)),
            publishOverlay ?? ((_, _, _) => updateOverlay?.Invoke()),
            clearOverlay ?? (static () => { }),
            static text => text,
            resolveInterlocutorHintsAsync ??
            (static (_, _, _, _) => Task.FromResult(default(DialogueInterlocutorHints))),
            dispatchFramework ?? DispatchInlineAsync,
            restoreNativeMutation: static () => { });
    }

    /// <summary>
    ///     Creates one stored Talk translation for async lookup tests.
    /// </summary>
    /// <param name="originalName">The original speaker name.</param>
    /// <param name="originalText">The original dialogue text.</param>
    /// <param name="translatedText">The translated dialogue text.</param>
    /// <returns>The stored Talk row.</returns>
    private static TalkMessage CreateStoredTalkMessage(
        string originalName,
        string originalText,
        string translatedText)
    {
        return new TalkMessage(
            originalName,
            originalText,
            "en",
            "en",
            string.Empty,
            translatedText,
            "pt-BR",
            (int)PluginEntry.TransEngines.Google,
            rtlLangTranslationImageData: null,
            DateTime.UtcNow,
            DateTime.UtcNow);
    }

    /// <summary>
    ///     Creates a BattleTalk handler with native-free publication delegates.
    /// </summary>
    /// <param name="translationService">The translation service.</param>
    /// <param name="updateOverlay">The overlay publication callback.</param>
    /// <param name="configuration">The optional handler configuration.</param>
    /// <param name="insertBattleTalkMessageAsync">The persistence callback.</param>
    /// <param name="findBattleTalkMessageAsync">The asynchronous lookup callback.</param>
    /// <param name="dispatchFramework">Controls when host callbacks run.</param>
    /// <param name="publishOverlay">Receives the actual published dialogue fields.</param>
    /// <returns>The configured handler.</returns>
    private static BattleTalkHandler CreateBattleTalkHandler(
        TranslationService translationService,
        Action? updateOverlay = null,
        Config? configuration = null,
        Func<BattleTalkMessage, CancellationToken, Task<string>>?
            insertBattleTalkMessageAsync = null,
        Func<BattleTalkMessage, CancellationToken, Task<BattleTalkMessage?>>?
            findBattleTalkMessageAsync = null,
        Func<string, string, SourceClientLanguage, CancellationToken,
            Task<DialogueInterlocutorHints>>? resolveInterlocutorHintsAsync = null,
        Func<Action, CancellationToken, Task>? dispatchFramework = null,
        Action<string, string, string>? publishOverlay = null)
    {
        return new BattleTalkHandler(
            configuration ?? new Config
            {
                TranslateBattleTalk = true,
                BattleTalkTranslationDisplayMode =
                    JournalTranslationDisplayMode.TooltipTranslation,
                Lang = 81,
            },
            translationService,
            findBattleTalkMessageAsync ??
            (static (_, _) => Task.FromResult<BattleTalkMessage?>(null)),
            insertBattleTalkMessageAsync ??
            (static (_, _) => Task.FromResult(string.Empty)),
            publishOverlay ?? ((_, _, _) => updateOverlay?.Invoke()),
            static () => { },
            static text => text,
            resolveInterlocutorHintsAsync ??
            (static (_, _, _, _) => Task.FromResult(default(DialogueInterlocutorHints))),
            dispatchFramework ?? DispatchInlineAsync);
    }

    /// <summary>
    ///     Creates one stored BattleTalk translation for async lookup tests.
    /// </summary>
    /// <param name="originalName">The original speaker name.</param>
    /// <param name="originalText">The original dialogue text.</param>
    /// <param name="translatedText">The translated dialogue text.</param>
    /// <returns>The stored BattleTalk row.</returns>
    private static BattleTalkMessage CreateStoredBattleTalkMessage(
        string originalName,
        string originalText,
        string translatedText)
    {
        return new BattleTalkMessage(
            originalName,
            originalText,
            "en",
            "en",
            string.Empty,
            translatedText,
            "pt-BR",
            (int)PluginEntry.TransEngines.Google,
            rtlLangTranslationImageData: null,
            DateTime.UtcNow,
            DateTime.UtcNow);
    }

    /// <summary>
    ///     Creates the test translation service.
    /// </summary>
    /// <param name="translator">The controlled translator.</param>
    /// <returns>The configured service.</returns>
    private static TranslationService CreateTranslationService(
        ITranslator translator)
    {
        return new TranslationService(
            static text => text,
            translator,
            translationEngine: (int)PluginEntry.TransEngines.Google);
    }

    /// <summary>
    ///     Creates the fixed fresh-line hints used by handler context tests.
    /// </summary>
    /// <returns>The resolved interlocutor hints.</returns>
    private static DialogueInterlocutorHints CreateInterlocutorHints()
    {
        return new DialogueInterlocutorHints(
            "npc",
            "female",
            "Alphinaud",
            "npc",
            "male",
            "QuestSheetDerived",
            2);
    }

    /// <summary>
    ///     Provides deterministic control over one asynchronous translation.
    /// </summary>
    private sealed class ControlledTranslator : ITranslator
    {
        private readonly TaskCompletionSource<string?> completion = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> requestStarted = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets the inputs received by the direct translator.</summary>
        public List<string> Requests { get; } = [];

        /// <summary>Fails the pending translation with a simulated transport error.</summary>
        public void Fail(Exception error)
        {
            this.completion.SetException(error);
        }

        /// <summary>
        ///     Completes the pending translation.
        /// </summary>
        /// <param name="translatedText">The translated result.</param>
        public void Complete(string translatedText)
        {
            this.completion.TrySetResult(translatedText);
        }

        /// <summary>
        ///     Waits until the handler reaches the translator callback.
        /// </summary>
        /// <returns>A task representing the wait.</returns>
        public Task WaitForRequestAsync()
        {
            return this.requestStarted.Task;
        }

        /// <inheritdoc />
        public string? Translate(
            string text,
            string sourceLanguage,
            string targetLanguage)
        {
            return null;
        }

        /// <inheritdoc />
        public Task<string?> TranslateAsync(
            string text,
            string sourceLanguage,
            string targetLanguage)
        {
            this.Requests.Add(text);
            this.requestStarted.TrySetResult(true);
            return this.completion.Task;
        }
    }

    /// <summary>Emulates a non-LLM engine that preserves the field delimiters in its draft.</summary>
    private sealed class GoogleDraftTranslator : ITranslator
    {
        /// <summary>Gets the number of provider requests.</summary>
        public int Calls { get; private set; }

        /// <inheritdoc />
        public string? Translate(string text, string sourceLanguage, string targetLanguage)
        {
            this.Calls++;
            return text.Replace("Guard", "Vigia", StringComparison.Ordinal)
                .Replace("Stay close.", "Permaneça junto.", StringComparison.Ordinal);
        }

        /// <inheritdoc />
        public Task<string?> TranslateAsync(string text, string sourceLanguage, string targetLanguage)
        {
            return Task.FromResult(this.Translate(text, sourceLanguage, targetLanguage));
        }
    }

    /// <summary>
    ///     Records the dialogue context passed to the context-aware translation
    ///     contract for a fresh line.
    /// </summary>
    private sealed class ContextAwareRecordingTranslator :
        ITranslator,
        IDialogueContextAwareTranslator
    {
        private readonly TaskCompletionSource<DialogueTranslationContext> context = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets the number of provider calls, including separate name requests.</summary>
        public int Calls { get; private set; }

        /// <summary>Gets the optional controlled response for a live primary translation or a review.</summary>
        public Func<CancellationToken, Task<StructuredDialogueTranslationResponse?>>? RespondAsync { get; init; }

        /// <inheritdoc />
        public string? Translate(
            string text,
            string sourceLanguage,
            string targetLanguage)
        {
            this.Calls++;
            return null;
        }

        /// <inheritdoc />
        public Task<string?> TranslateAsync(
            string text,
            string sourceLanguage,
            string targetLanguage)
        {
            this.Calls++;
            return Task.FromResult<string?>(null);
        }

        /// <inheritdoc />
        public Task<string?> TranslateAsync(
            string text,
            string sourceLanguage,
            string targetLanguage,
            DialogueTranslationContext dialogueContext)
        {
            this.Calls++;
            this.context.TrySetResult(dialogueContext);
            return Task.FromResult<string?>("Fique perto.");
        }

        /// <inheritdoc />
        public Task<StructuredDialogueTranslationResponse?> TranslateDialogueAsync(
            string text,
            string sourceLanguage,
            string targetLanguage,
            DialogueTranslationContext dialogueContext,
            CancellationToken cancellationToken = default)
        {
            this.Calls++;
            this.context.TrySetResult(dialogueContext);
            return this.RespondAsync?.Invoke(cancellationToken) ?? Task.FromResult<StructuredDialogueTranslationResponse?>(
                new StructuredDialogueTranslationResponse("Guarda", "Fique perto."));
        }

        /// <summary>
        ///     Waits for the first context-aware dialogue translation request.
        /// </summary>
        /// <returns>The captured dialogue context.</returns>
        public Task<DialogueTranslationContext> WaitForDialogueContextAsync()
        {
            return this.context.Task;
        }
    }

    /// <summary>
    ///     Translates dialogue text while failing speaker-name translation.
    /// </summary>
    private sealed class BodySuccessSpeakerFailureTranslator : ITranslator
    {
        /// <inheritdoc />
        public string? Translate(
            string text,
            string sourceLanguage,
            string targetLanguage)
        {
            return null;
        }

        /// <inheritdoc />
        public Task<string?> TranslateAsync(
            string text,
            string sourceLanguage,
            string targetLanguage)
        {
            return text == "Alphinaud"
                ? Task.FromException<string?>(
                    new InvalidOperationException("Speaker translation failed."))
                : Task.FromResult<string?>("Entendido.");
        }
    }
}

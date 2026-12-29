// <copyright file="DialogueRetranslationTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.AddonHandlers.Talk;
using Echoglossian.NativeUI.Helpers;
using Echoglossian.Translators;
using Microsoft.EntityFrameworkCore;
using Xunit;
using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Mock.Tests;

/// <summary>Exercises explicit retranslation of the last captured dialogue using the hosted SQLite writer.</summary>
public sealed class DialogueRetranslationTests
{
    /// <summary>Verifies that a manual refresh persists both fields but publishes only while the line is current.</summary>
    /// <param name="battle">Whether to exercise BattleTalk instead of Talk.</param>
    /// <param name="advance">Whether another line arrives before the framework callback runs.</param>
    /// <param name="retire">Whether the source is retired after the write and before publication.</param>
    /// <returns>A task that completes after verifying the stored row and the published state.</returns>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public async Task RetranslateVisibleTextAndPersistAsync_WritesBothFieldsFromOneRequest(
        bool battle, bool advance, bool retire)
    {
        using var started = await new TestBoot().StartPluginAsync();
        var config = new Config { Lang = 81, TranslateTalkNpcNames = true, TranslateBattleTalkNpcNames = true };
        var translator = new RecordingTranslator();
        var service = new TranslationService(static text => text, translator);
        var queued = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var overlay = new List<(string Name, string Text)>();
        using var talk = new TalkHandler(
            config, service, (_, _) => Task.FromResult<TalkMessage?>(null), (_, _) => Task.FromResult(string.Empty),
            (name, text, _) => overlay.Add((name, text)), () => { }, text => text,
            (_, _, _, _) => Task.FromResult(default(DialogueInterlocutorHints)), DispatchAsync);
        using var battleTalk = new BattleTalkHandler(
            config, service, (_, _) => Task.FromResult<BattleTalkMessage?>(null), (_, _) => Task.FromResult(string.Empty),
            (name, text, _) => overlay.Add((name, text)), () => { }, text => text,
            (_, _, _, _) => Task.FromResult(default(DialogueInterlocutorHints)), DispatchAsync);
        Assert.True(RuntimeLanguageHelper.TryResolveCurrentSourceLanguage(out var source));
        talk.InvalidateStateForSource(source);
        battleTalk.InvalidateStateForSource(source);
        // Queue the captured frame without dispatching a live translation. The debugger action recaptures it.
        Assert.True(battle
            ? battleTalk.TryQueueTranslation("Guard", "Stay close.", source, out _, out _)
            : talk.TryQueueTranslation("Guard", "Stay close.", source, out _, out _));

        IVisibleDialogueRetranslationHandler handler = battle ? battleTalk : talk;
        var pending = handler.RetranslateVisibleTextAndPersistAsync();
        var publish = await queued.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(pending.IsCompleted);
        Assert.Empty(overlay);
        if (advance)
        {
            Assert.True(battle
                ? battleTalk.TryQueueTranslation("Guard", "Move on.", source, out _, out _)
                : talk.TryQueueTranslation("Guard", "Move on.", source, out _, out _));
        }
        else if (retire)
        {
            talk.InvalidateStateForSource(null);
            battleTalk.InvalidateStateForSource(null);
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
        }

        // A retired scope cancels the dispatcher wait. Simulate even a late callback from that tick.
        publish();
        dispatched.SetResult();
        var outcome = await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(outcome.Success, outcome.Message);
        var surface = battle ? VisibleStorySurfaceKind.BattleTalk : VisibleStorySurfaceKind.Talk;
        Assert.Equal(advance || retire
            ? VisibleStorySurfaceText.GetPersistedButVisibleChangedMessage(surface)
            : VisibleStorySurfaceText.GetRetranslatedAndPersistedMessage(surface), outcome.Message);
        Assert.Equal(advance, battle ? battleTalk.IsTranslationInFlight : talk.IsTranslationInFlight);
        var hasTranslation = battle
            ? battleTalk.TryGetCurrentResolvedTranslation(source, out _, out _, out _, out var replacement)
            : talk.TryGetCurrentResolvedTranslation(source, out _, out _, out _, out replacement);
        if (advance || retire)
        {
            Assert.Empty(overlay);
            Assert.False(hasTranslation);
        }
        else
        {
            Assert.Equal(("Guarda", "Fique perto."), Assert.Single(overlay));
            Assert.True(hasTranslation);
            Assert.Equal("Fique perto.", replacement);
        }

        var request = Assert.Single(translator.Requests);
        Assert.Contains("Guard", request);
        Assert.Contains("Stay close.", request);
        await using var db = new EchoglossianDbContext(PluginEntry.ConfigDirectory);
        if (battle)
        {
            var row = await db.Set<BattleTalkMessage>().SingleAsync(row => row.OriginalBattleTalkMessage == "Stay close.");
            Assert.Equal("Guarda", row.TranslatedSenderName);
            Assert.Equal("Fique perto.", row.TranslatedBattleTalkMessage);
        }
        else
        {
            var row = await db.Set<TalkMessage>().SingleAsync(row => row.OriginalTalkMessage == "Stay close.");
            Assert.Equal("Guarda", row.TranslatedSenderName);
            Assert.Equal("Fique perto.", row.TranslatedTalkMessage);
        }

        Task DispatchAsync(Action publishOnFramework, CancellationToken token)
        {
            var waiting = dispatched.Task.WaitAsync(token);
            queued.SetResult(publishOnFramework);
            return waiting;
        }
    }

    /// <summary>Translates the two known field values in the provider payload.</summary>
    private sealed class RecordingTranslator : ITranslator
    {
        public List<string> Requests { get; } = [];

        /// <inheritdoc/>
        public string? Translate(string text, string sourceLanguage, string targetLanguage)
        {
            this.Requests.Add(text);
            return text.Replace("Guard", "Guarda", StringComparison.Ordinal)
                .Replace("Stay close.", "Fique perto.", StringComparison.Ordinal);
        }

        /// <inheritdoc/>
        public Task<string?> TranslateAsync(string text, string sourceLanguage, string targetLanguage)
        {
            return Task.FromResult(this.Translate(text, sourceLanguage, targetLanguage));
        }
    }
}

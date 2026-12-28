// <copyright file="DialogueRetranslationTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.AddonHandlers.Talk;
using Echoglossian.Translators;
using Microsoft.EntityFrameworkCore;
using Xunit;
using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Mock.Tests;

/// <summary>Exercises explicit retranslation of the last captured dialogue using the hosted SQLite writer.</summary>
public sealed class DialogueRetranslationTests
{
    /// <summary>Verifies the named fields share one provider request and reach their respective database columns.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetranslateVisibleTextAndPersistAsync_WritesBothFieldsFromOneRequest(bool battle)
    {
        using var started = await new TestBoot().StartPluginAsync();
        var config = new Config { Lang = 81, TranslateTalkNpcNames = true, TranslateBattleTalkNpcNames = true };
        var translator = new RecordingTranslator();
        var service = new TranslationService(static text => text, translator);
        using var talk = new TalkHandler(
            config, service, (_, _) => Task.FromResult<TalkMessage?>(null), _ => Task.FromResult(string.Empty),
            (_, _, _) => { }, () => { }, text => text, (_, _, _, _) => Task.FromResult(default(DialogueInterlocutorHints)));
        using var battleTalk = new BattleTalkHandler(
            config, service, (_, _) => Task.FromResult<BattleTalkMessage?>(null), _ => Task.FromResult(string.Empty),
            (_, _, _) => { }, () => { }, text => text, (_, _, _, _) => Task.FromResult(default(DialogueInterlocutorHints)));
        Assert.True(RuntimeLanguageHelper.TryResolveCurrentSourceLanguage(out var source));
        talk.InvalidateStateForSource(source);
        battleTalk.InvalidateStateForSource(source);
        // Queue the captured frame without dispatching a live translation. The debugger action recaptures it.
        Assert.True(battle
            ? battleTalk.TryQueueTranslation("Guard", "Stay close.", source, out _, out _)
            : talk.TryQueueTranslation("Guard", "Stay close.", source, out _, out _));

        IVisibleDialogueRetranslationHandler handler = battle ? battleTalk : talk;
        var outcome = await handler.RetranslateVisibleTextAndPersistAsync();

        Assert.True(outcome.Success, outcome.Message);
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

// <copyright file="LocalGlossaryPersistenceTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.AddonHandlers.Talk;
using Echoglossian.Translators;

using Microsoft.EntityFrameworkCore;
using Xunit;

using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Mock.Tests;

/// <summary>Exercises the hosted SQLite writer and managed dialogue publication.</summary>
public sealed class LocalGlossaryPersistenceTests
{
    /// <summary>
    ///     Both a new line and a fresh handler reading it back keep the original
    ///     overlay in swap mode. Only the native candidate uses the glossary.
    /// </summary>
    [Fact]
    public async Task Talk_SwapLeavesOriginalOverlayAndRawSqliteRowIntact()
    {
        using var started = await new TestBoot().StartPluginAsync();
        var path = Path.Combine(started.StateRoot.FullName, "terms.json");
        await File.WriteAllTextAsync(
            path,
            """[{"source_text":"Gate","output_match":"Portal","target_text":"Portão"}]""");
        var config = new Config
        {
            TranslateTalk = true,
            TranslateTalkNpcNames = false,
            TalkTranslationDisplayMode = JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips,
            EnableLocalGlossaryReplacements = true,
            RemoveDiacriticsWhenUsingReplacementTalkBTalk = true,
            Lang = 28,
        };
        var source = new SourceClientLanguage("en", "en");
        var translator = new GateTranslator();
        var service = new TranslationService(static text => text, translator, (int)PluginEntry.TransEngines.Google);
        await using var db = new EchoglossianDbContext(PluginEntry.ConfigDirectory);
        try
        {
            Assert.True(await StructuredDialogueGlossaryStore.RefreshAsync(path, CancellationToken.None, false, true));
            for (var pass = 0; pass < 2; pass++)
            {
                var overlay = string.Empty;
                using var handler = new TalkHandler(
                    config,
                    service,
                    (lookup, token) => db.Set<TalkMessage>().AsNoTracking().SingleOrDefaultAsync(
                        row => row.OriginalTalkMessage == lookup.OriginalTalkMessage, token),
                    PluginEntry.InsertTalkData,
                    (_, line, _) => overlay = line,
                    static () => { },
                    static text => text.Replace('ã', 'a'),
                    static (_, _, _, _) => Task.FromResult(default(DialogueInterlocutorHints)),
                    restoreNativeMutation: static () => { });
                handler.InvalidateStateForSource(source);
                Assert.True(handler.TryQueueTranslation(
                    "Guard", "Open the Gate!", source, out var id, out var operation));
                await handler.ResolveTranslationAsync(
                    "Guard", "Open the Gate!", id, source, operation, operation.CancellationToken);
                Assert.Equal("Open the Gate!", overlay);
                Assert.True(handler.TryGetCurrentResolvedTranslation(
                    source, out _, out var translated, out _, out var native));
                Assert.Equal("Abra o Portão!", translated);
                Assert.Equal("Abra o Portao!", native);
                Assert.Equal(1, translator.Requests);
                var saved = await db.Set<TalkMessage>().AsNoTracking()
                    .SingleAsync(row => row.OriginalTalkMessage == "Open the Gate!");
                Assert.Equal("Abra o Portal!", saved.TranslatedTalkMessage);
            }
        }
        finally
        {
            StructuredDialogueGlossaryStore.Clear();
        }
    }

    /// <summary>Supplies deterministic provider output without a network request.</summary>
    private sealed class GateTranslator : ITranslator
    {
        /// <summary>Gets the number of calls to this translator.</summary>
        public int Requests { get; private set; }

        /// <inheritdoc />
        public string Translate(string text, string sourceLanguage, string targetLanguage)
        {
            this.Requests++;
            return "Abra o Portal!";
        }

        /// <inheritdoc />
        public Task<string?> TranslateAsync(string text, string sourceLanguage, string targetLanguage)
        {
            return Task.FromResult<string?>(this.Translate(text, sourceLanguage, targetLanguage));
        }
    }
}

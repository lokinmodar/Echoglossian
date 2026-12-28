// <copyright file="TripleTriadCardTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.Helpers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Checks card identity through SQLite, cache reload and presentation.</summary>
public sealed class TripleTriadCardTests
{
    /// <summary>Verifies fresh creation and upgrade with content-scoped reuse across patches.</summary>
    /// <param name="upgrade">Start from the previous schema when true.</param>
    /// <returns>The isolated SQLite test.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Card_ReopensAcrossVersionsAndRejectsStaleText(bool upgrade)
    {
        var directory = Directory.CreateTempSubdirectory();
        var cache = ReferenceTextCacheRegistry.TripleTriadCardTexts;
        var scope = new TranslationReuseScope("en", "pt", 0, true);
        var card = new ReferenceTextCanonicalPayload { ReferenceId = 1, Name = "Dodo", Description = "Bird" };
        var translation = new ReferenceTextCanonicalPayload { TranslatedName = "Dodô", TranslatedDescription = "Ave" };
        var row = ReferenceTextPersistenceHelper.CreateCanonicalRow<TripleTriadCardText>(
            "en", "pt", 0, null, card, translation);
        try
        {
            await using (var db = new EchoglossianDbContext(directory.FullName))
            {
                if (upgrade)
                {
                    await db.Database.MigrateAsync("20261201153651_AddMainCommandCategoryTexts");
                }

                await db.Database.MigrateAsync();
            }

            await CanonicalPersistenceFixture.UpsertAsync(directory.FullName, row, db => db.TripleTriadCardTexts);
            await using var reopened = new EchoglossianDbContext(directory.FullName);
            Assert.Single(await reopened.TripleTriadCardTexts.ToListAsync());
            await cache.PreloadAsync(reopened, CancellationToken.None);
            foreach (var version in new[] { "7.3", "7.4" })
            {
                var probe = ReferenceTextPersistenceHelper.CreateCanonicalRow<TripleTriadCardText>(
                    "en", "pt", 0, version, card);
                var hit = await ReferenceTextPersistenceHelper.FindReferenceTextAsync(
                    reopened, probe, scope, db => db.TripleTriadCardTexts, CancellationToken.None);
                Assert.Equal("Ave", hit?.TranslatedDescription);
                Assert.Equal("Dodô", cache.TryFindCanonicalMatch(1, scope, version, card.ComputeSourceContentHash())?.TranslatedName);
            }

            Assert.Equal("Dodô\n\nAve", Echoglossian.BuildTripleTriadCardText(card, scope, out _, out var complete));
            Assert.True(complete);
            card.ReferenceId = 2;
            Assert.Equal("Dodo\n\nBird", Echoglossian.BuildTripleTriadCardText(card, scope, out _, out complete));
            Assert.False(complete);
            card.ReferenceId = 1;
            card.Description = "Changed";
            Assert.Equal("Dodo\n\nChanged", Echoglossian.BuildTripleTriadCardText(card, scope, out _, out complete));
            Assert.False(complete);
            var changed = ReferenceTextPersistenceHelper.CreateCanonicalRow<TripleTriadCardText>(
                "en", "pt", 0, null, card);
            Assert.Null(await ReferenceTextPersistenceHelper.FindReferenceTextAsync(
                reopened, changed, scope, db => db.TripleTriadCardTexts, CancellationToken.None));
        }
        finally
        {
            cache.Clear();
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                $"Data Source={Path.Combine(directory.FullName, "Echoglossian.db")}");
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
            directory.Delete(true);
        }
    }

    /// <summary>Failed description translation retains the current original and respects the engine scope.</summary>
    [Fact]
    public void Card_PartialTranslationFallsBackPerField()
    {
        var cache = ReferenceTextCacheRegistry.TripleTriadCardTexts;
        var card = new ReferenceTextCanonicalPayload { ReferenceId = 2, Name = "Card", Description = "Original" };
        var translation = new ReferenceTextCanonicalPayload { TranslatedName = "Carta", TranslatedDescription = " " };
        var scope = new TranslationReuseScope("en", "pt", 0, true);
        try
        {
            cache.Update(ReferenceTextPersistenceHelper.CreateCanonicalRow<TripleTriadCardText>(
                "en", "pt", 0, null, card, translation));
            Assert.Equal("Carta\n\nOriginal", Echoglossian.BuildTripleTriadCardText(card, scope, out _, out var complete));
            Assert.False(complete);
            var other = scope with { TranslationEngine = 1 };
            Assert.Equal("Card\n\nOriginal", Echoglossian.BuildTripleTriadCardText(card, other, out _, out _));
            card.Description = null;
            Assert.Equal("Card", Echoglossian.BuildTripleTriadCardText(card, scope, out _, out _));
        }
        finally
        {
            cache.Clear();
        }
    }
}

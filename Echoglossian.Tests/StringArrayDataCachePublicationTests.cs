// <copyright file="StringArrayDataCachePublicationTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.Helpers;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers worker publication into the shared StringArrayData cache.
/// </summary>
public sealed class StringArrayDataCachePublicationTests
{
    private static readonly TranslationReuseScope Scope =
        new("en", "pt-BR", 0, true);

    /// <summary>
    ///     Ensures reset rejects stale preload, read, and committed-row callbacks.
    /// </summary>
    [Fact]
    public void Clear_RejectsPublicationFromPreviousSession()
    {
        StringArrayDataCacheManager.Clear();
        var generation = StringArrayDataCacheManager.Generation;
        StringArrayDataCacheManager.Clear();

        try
        {
            StringArrayDataCacheManager.PublishPreloaded(
                [CreateRow(1, "old")],
                generation);
            StringArrayDataCacheManager.Update(
                CreateRow(2, "late"),
                generation);

            Assert.False(StringArrayDataCacheManager.IsPreloaded);
            Assert.Empty(StringArrayDataCacheManager.GetCandidates(
                "Character",
                "Character:Profile",
                Scope,
                "7.3"));
        }
        finally
        {
            StringArrayDataCacheManager.Clear();
        }
    }

    /// <summary>
    ///     Ensures a slower initial read cannot replace a newly committed value.
    /// </summary>
    [Fact]
    public void PublishPreloaded_PreservesNewerCommittedRows()
    {
        StringArrayDataCacheManager.Clear();

        try
        {
            var generation = StringArrayDataCacheManager.Generation;
            var committed = CreateRow(1, "new translation");
            StringArrayDataCacheManager.Update(committed, generation);
            StringArrayDataCacheManager.PublishPreloaded(
                [CreateRow(1, "old translation"), CreateRow(2, "other")],
                generation);

            Assert.True(StringArrayDataCacheManager.IsPreloaded);
            var resolved = StringArrayDataCacheManager.TryFindCanonicalMatch(
                committed.Type!,
                committed.ContextKey!,
                Scope,
                committed.GameVersion,
                committed.SourceContentHash!);
            Assert.Equal("new translation", GetTranslatedText(resolved));
            Assert.Equal(2, StringArrayDataCacheManager.GetCandidates(
                "Character",
                "Character:Profile",
                Scope,
                "7.3").Count);
        }
        finally
        {
            StringArrayDataCacheManager.Clear();
        }
    }

    /// <summary>
    ///     Ensures readers retain stable candidate snapshots during worker
    ///     publication.
    /// </summary>
    [Fact]
    public async Task GetCandidates_RemainsSafeDuringConcurrentPublication()
    {
        StringArrayDataCacheManager.Clear();

        try
        {
            var generation = StringArrayDataCacheManager.Generation;
            StringArrayDataCacheManager.Update(CreateRow(1, "initial"), generation);
            var snapshot = StringArrayDataCacheManager.GetCandidates(
                "Character",
                "Character:Profile",
                Scope,
                "7.3");

            await Task.WhenAll(
                Task.Run(() =>
                {
                    for (var i = 1; i <= 100; i++)
                    {
                        StringArrayDataCacheManager.Update(
                            CreateRow(i, "updated"),
                            generation);
                    }
                }),
                Task.Run(() =>
                {
                    for (var i = 1; i <= 100; i++)
                    {
                        var candidates = StringArrayDataCacheManager.GetCandidates(
                            "Character",
                            "Character:Profile",
                            Scope,
                            "7.3");
                        Assert.All(candidates, row =>
                            Assert.Equal("Character", row.Type));
                    }
                }));

            Assert.Single(snapshot);
            Assert.Equal("initial", GetTranslatedText(snapshot[0]));
            Assert.Equal(100, StringArrayDataCacheManager.GetCandidates(
                "Character",
                "Character:Profile",
                Scope,
                "7.3").Count);
        }
        finally
        {
            StringArrayDataCacheManager.Clear();
        }
    }

    /// <summary>Creates one committed canonical row.</summary>
    /// <param name="id">The persisted identifier and source discriminator.</param>
    /// <param name="translation">The translated text.</param>
    /// <returns>The canonical row.</returns>
    private static StringArrayDatas CreateRow(int id, string translation)
    {
        var original = new StringArrayStructuredPayload
        {
            Type = "Character",
            ContextKey = "Character:Profile",
            SchemaVersion = 1,
        };
        original.Slots[0] = new StringArrayStructuredSlot
        {
            SemanticKey = "name",
            OriginalText = $"source-{id}",
            IsVisible = true,
            IsTranslatable = true,
        };
        var translated = new StringArrayStructuredPayload
        {
            Type = "Character",
            ContextKey = "Character:Profile",
            SchemaVersion = 1,
        };
        translated.Slots[0] = new StringArrayStructuredSlot
        {
            SemanticKey = "name",
            OriginalText = $"source-{id}",
            TranslatedText = translation,
            IsVisible = true,
            IsTranslatable = true,
        };
        var row = StringArrayDataPersistenceHelper.CreateCanonicalRow(
            "Character",
            "en",
            "pt-BR",
            0,
            "7.3",
            original,
            translated);
        row.Id = id;
        return row;
    }

    /// <summary>Reads the first translated slot from a cached row.</summary>
    /// <param name="row">The cached row.</param>
    /// <returns>The translated text, or <see langword="null" />.</returns>
    private static string? GetTranslatedText(StringArrayDatas? row)
    {
        return row?.TranslatedStructuredPayload == null
            ? null
            : StringArrayStructuredPayload.Deserialize(
                row.TranslatedStructuredPayload)?.Slots[0].TranslatedText;
    }
}

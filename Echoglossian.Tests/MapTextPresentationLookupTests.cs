// <copyright file="MapTextPresentationLookupTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.DBManagerUI;
using Echoglossian.EFCoreSqlite.Models;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers cache-only, context-scoped map presentation lookup behavior.
/// </summary>
public sealed class MapTextPresentationLookupTests
{
    private static readonly TranslationReuseScope Scope = new(
        "en",
        "pt-BR",
        0,
        RequireMatchingEngine: false);

    private static readonly TranslationReuseScope GermanScope = new(
        "de",
        "pt-BR",
        0,
        RequireMatchingEngine: false);

    /// <summary>
    ///     Ensures primary and NameNoArticle fields resolve in both directions
    ///     from the committed shared cache.
    /// </summary>
    [Fact]
    public void Build_ContextRows_ResolveOriginalAndTranslatedForms()
    {
        ReferenceTextCacheRegistry.MapTexts.Clear();
        try
        {
            var builder = new MapSheetCatalogBuilder();
            builder.AddMap(100, 10, 1);
            builder.AddSource(
                MapTextSourceKind.PlaceName,
                1,
                "der Finsterwald",
                "Finsterwald",
                "im Finsterwald");
            var catalog = builder.Build("de", "7.4");
            ReferenceTextCacheRegistry.MapTexts.Update(CreateRow(
                catalog,
                MapTextSourceKind.PlaceName,
                1,
                "A Floresta Negra",
                "Floresta Negra",
                "na Floresta Negra"));

            var lookup = MapTextPresentationLookup.Build(
                catalog,
                catalog.GetContextIdentities(100, 0),
                GermanScope,
                "7.4");

            Assert.True(lookup.TryResolve(
                "der Finsterwald",
                out var primary));
            Assert.Equal("A Floresta Negra", primary.TranslatedText);
            Assert.True(lookup.TryResolve(
                "Floresta Negra",
                out var secondary));
            Assert.Equal("Finsterwald", secondary.OriginalText);
            Assert.True(lookup.TryResolve(
                "im Finsterwald",
                out var prepositional));
            Assert.Equal("na Floresta Negra", prepositional.TranslatedText);
            Assert.Equal(3, lookup.Count);
        }
        finally
        {
            ReferenceTextCacheRegistry.MapTexts.Clear();
        }
    }

    /// <summary>
    ///     Ensures rows outside the selected map context never enter the
    ///     presentation lookup.
    /// </summary>
    [Fact]
    public void Build_UnrelatedMapRow_IsExcluded()
    {
        ReferenceTextCacheRegistry.MapTexts.Clear();
        try
        {
            var builder = new MapSheetCatalogBuilder();
            builder.AddMap(100, 10, 1);
            builder.AddMap(200, 20, 2);
            builder.AddSource(MapTextSourceKind.PlaceName, 1, "Gridania", null);
            builder.AddSource(MapTextSourceKind.PlaceName, 2, "Ul'dah", null);
            var catalog = builder.Build("en", "7.4");
            ReferenceTextCacheRegistry.MapTexts.Update(CreateRow(
                catalog,
                MapTextSourceKind.PlaceName,
                1,
                "Gridânia",
                null));
            ReferenceTextCacheRegistry.MapTexts.Update(CreateRow(
                catalog,
                MapTextSourceKind.PlaceName,
                2,
                "Ul'dah",
                null));

            var lookup = MapTextPresentationLookup.Build(
                catalog,
                catalog.GetContextIdentities(100, 0),
                Scope,
                "7.4");

            Assert.True(lookup.TryResolve("Gridania", out _));
            Assert.False(lookup.TryResolve("Ul'dah", out _));
        }
        finally
        {
            ReferenceTextCacheRegistry.MapTexts.Clear();
        }
    }

    /// <summary>
    ///     Ensures conflicting canonical pairs remain game-owned instead of
    ///     applying a guessed translation.
    /// </summary>
    [Fact]
    public void Build_AmbiguousVisibleText_IsExcluded()
    {
        ReferenceTextCacheRegistry.MapTexts.Clear();
        try
        {
            var builder = new MapSheetCatalogBuilder();
            builder.AddMap(100, 10, 1, 2);
            builder.AddSource(MapTextSourceKind.PlaceName, 1, "The Reach", null);
            builder.AddSource(MapTextSourceKind.PlaceName, 2, "The Reach", null);
            var catalog = builder.Build("en", "7.4");
            ReferenceTextCacheRegistry.MapTexts.Update(CreateRow(
                catalog,
                MapTextSourceKind.PlaceName,
                1,
                "O Alcance",
                null));
            ReferenceTextCacheRegistry.MapTexts.Update(CreateRow(
                catalog,
                MapTextSourceKind.PlaceName,
                2,
                "A Extensão",
                null));

            var lookup = MapTextPresentationLookup.Build(
                catalog,
                catalog.GetContextIdentities(100, 0),
                Scope,
                "7.4");

            Assert.False(lookup.TryResolve("The Reach", out _));
        }
        finally
        {
            ReferenceTextCacheRegistry.MapTexts.Clear();
        }
    }

    /// <summary>
    ///     Ensures a cache row for an older source payload cannot match a
    ///     changed sheet source merely because the typed RowId stayed stable.
    /// </summary>
    [Fact]
    public void Build_ChangedCanonicalSourceHash_IsExcluded()
    {
        ReferenceTextCacheRegistry.MapTexts.Clear();
        try
        {
            var staleBuilder = new MapSheetCatalogBuilder();
            staleBuilder.AddMap(100, 10, 1);
            staleBuilder.AddSource(
                MapTextSourceKind.PlaceName,
                1,
                "Old Camp Name",
                null);
            var staleCatalog = staleBuilder.Build("en", "7.3");
            ReferenceTextCacheRegistry.MapTexts.Update(CreateRow(
                staleCatalog,
                MapTextSourceKind.PlaceName,
                1,
                "Nome Antigo",
                null,
                gameVersion: "7.4"));

            var currentBuilder = new MapSheetCatalogBuilder();
            currentBuilder.AddMap(100, 10, 1);
            currentBuilder.AddSource(
                MapTextSourceKind.PlaceName,
                1,
                "New Camp Name",
                null);
            var currentCatalog = currentBuilder.Build("en", "7.4");

            var lookup = MapTextPresentationLookup.Build(
                currentCatalog,
                currentCatalog.GetContextIdentities(100, 0),
                Scope,
                "7.4");

            Assert.False(lookup.TryResolve("Old Camp Name", out _));
            Assert.False(lookup.TryResolve("New Camp Name", out _));
        }
        finally
        {
            ReferenceTextCacheRegistry.MapTexts.Clear();
        }
    }

    private static MapText CreateRow(
        MapSheetCatalog catalog,
        MapTextSourceKind sourceKind,
        uint referenceId,
        string translatedName,
        string? translatedSecondary,
        string? translatedPrepositional = null,
        string gameVersion = "7.4")
    {
        Assert.True(catalog.TryGetSource(
            new MapTextIdentity(sourceKind, referenceId),
            out var source));
        var original = source.ToPayload();
        var translated = source.ToPayload();
        translated.TranslatedName = translatedName;
        translated.TranslatedDescription = translatedSecondary;
        translated.TranslatedNamePrepositional = translatedPrepositional;
        return MapTextPersistenceHelper.CreateCanonicalRow(
            sourceKind,
            catalog.SourceLanguage,
            "pt-BR",
            0,
            gameVersion,
            original,
            translated);
    }
}

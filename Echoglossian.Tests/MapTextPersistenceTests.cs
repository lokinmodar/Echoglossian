// <copyright file="MapTextPersistenceTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.DBManagerUI;
using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.Helpers;

using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers the canonical identity and additive persistence contract for map
///     sheet text.
/// </summary>
public sealed class MapTextPersistenceTests
{
    /// <summary>
    ///     Ensures independent sheet namespaces cannot share one source hash
    ///     when their RowIds and visible text happen to match.
    /// </summary>
    [Fact]
    public void ComputeSourceContentHash_SameRowAcrossKinds_RemainsDistinct()
    {
        var placeName = CreatePayload(
            MapTextSourceKind.PlaceName,
            7,
            "Fair Skies");
        var weather = CreatePayload(
            MapTextSourceKind.Weather,
            7,
            "Fair Skies");

        Assert.NotEqual(
            placeName.ComputeSourceContentHash(),
            weather.ComputeSourceContentHash());
    }

    /// <summary>
    ///     Ensures the map row factory carries the typed sheet identity into
    ///     the persisted row and serialized canonical payload.
    /// </summary>
    [Fact]
    public void CreateCanonicalRow_CarriesTypedSheetIdentity()
    {
        var original = CreatePayload(
            MapTextSourceKind.Weather,
            2,
            "Fair Skies",
            "Clear and calm weather.");
        var translated = CreatePayload(
            MapTextSourceKind.Weather,
            2,
            "Fair Skies",
            "Clear and calm weather.",
            "Céu limpo",
            "Clima limpo e calmo.");

        var row = MapTextPersistenceHelper.CreateCanonicalRow(
            MapTextSourceKind.Weather,
            "en",
            "pt-BR",
            0,
            "7.4",
            original,
            translated);

        var serialized = ReferenceTextCanonicalPayload.Deserialize(
            row.CanonicalPayloadAsText);
        Assert.Equal(MapTextSourceKind.Weather, row.SourceKind);
        Assert.Equal(original.ComputeSourceContentHash(), row.SourceContentHash);
        Assert.Equal("Weather", serialized?.ReferenceKind);
        Assert.Equal("Céu limpo", serialized?.TranslatedName);
    }

    /// <summary>
    ///     Ensures the German-relevant PlaceName prepositional form is stored,
    ///     translated, serialized, and included in the canonical source hash.
    /// </summary>
    [Fact]
    public void CreateCanonicalRow_CarriesPlaceNamePrepositionalForm()
    {
        var original = CreatePayload(
            MapTextSourceKind.PlaceName,
            12,
            "der Finsterwald",
            "Finsterwald",
            namePrepositional: "im Finsterwald");
        var translated = CreatePayload(
            MapTextSourceKind.PlaceName,
            12,
            "der Finsterwald",
            "Finsterwald",
            translatedName: "a Floresta Negra",
            translatedDescription: "Floresta Negra",
            namePrepositional: "im Finsterwald",
            translatedNamePrepositional: "na Floresta Negra");

        var row = MapTextPersistenceHelper.CreateCanonicalRow(
            MapTextSourceKind.PlaceName,
            "de",
            "pt-BR",
            0,
            "7.4",
            original,
            translated);
        var serialized = ReferenceTextCanonicalPayload.Deserialize(
            row.CanonicalPayloadAsText);

        Assert.Equal("im Finsterwald", row.OriginalNamePrepositional);
        Assert.Equal("na Floresta Negra", row.TranslatedNamePrepositional);
        Assert.Equal(
            "im Finsterwald",
            serialized?.NamePrepositional);
        Assert.Equal(
            "na Floresta Negra",
            serialized?.TranslatedNamePrepositional);
        Assert.NotEqual(
            original.ComputeSourceContentHash(),
            CreatePayload(
                MapTextSourceKind.PlaceName,
                12,
                "der Finsterwald",
                "Finsterwald").ComputeSourceContentHash());
    }

    /// <summary>
    ///     Ensures one table and cache can retain PlaceName and Weather rows
    ///     with the same RowId without replacing either identity.
    /// </summary>
    [Fact]
    public void MapTexts_SameReferenceIdAcrossKinds_CoexistInDatabaseAndCache()
    {
        var configDir = CreateTempConfigDir();
        ReferenceTextCacheRegistry.MapTexts.Clear();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var placeNamePayload = CreatePayload(
                MapTextSourceKind.PlaceName,
                7,
                "The Rak'tika Greatwood",
                translatedName: "A Grande Floresta Rak'tika");
            var weatherPayload = CreatePayload(
                MapTextSourceKind.Weather,
                7,
                "Umbral Wind",
                translatedName: "Vento Umbral");
            var placeNameRow = CreateTranslatedRow(
                MapTextSourceKind.PlaceName,
                placeNamePayload);
            var weatherRow = CreateTranslatedRow(
                MapTextSourceKind.Weather,
                weatherPayload);

            ReferenceTextPersistenceHelper.InsertReferenceText(
                configDir,
                placeNameRow,
                static context => context.MapTexts);
            ReferenceTextPersistenceHelper.InsertReferenceText(
                configDir,
                weatherRow,
                static context => context.MapTexts);

            using (var context = new EchoglossianDbContext(configDir))
            {
                var storedRows = context.MapTexts
                    .AsNoTracking()
                    .OrderBy(row => row.SourceKind)
                    .ToList();
                Assert.Collection(
                    storedRows,
                    row => Assert.Equal(
                        MapTextSourceKind.PlaceName,
                        row.SourceKind),
                    row => Assert.Equal(
                        MapTextSourceKind.Weather,
                        row.SourceKind));
            }

            var aggregateRevision = ReferenceTextCacheRegistry.Revision;
            var mapRevision = ReferenceTextCacheRegistry.MapTexts.Revision;
            ReferenceTextCacheRegistry.MapTexts.Update(placeNameRow);
            ReferenceTextCacheRegistry.MapTexts.Update(weatherRow);
            Assert.Equal(aggregateRevision, ReferenceTextCacheRegistry.Revision);
            Assert.True(ReferenceTextCacheRegistry.MapTexts.Revision > mapRevision);
            var scope = new TranslationReuseScope("en", "pt-BR", 0, true);
            var cachedPlaceName = ReferenceTextCacheRegistry.MapTexts
                .TryFindCanonicalMatch(
                    7,
                    scope,
                    "7.4",
                    placeNameRow.SourceContentHash!);
            var cachedWeather = ReferenceTextCacheRegistry.MapTexts
                .TryFindCanonicalMatch(
                    7,
                    scope,
                    "7.4",
                    weatherRow.SourceContentHash!);

            Assert.Equal(
                MapTextSourceKind.PlaceName,
                cachedPlaceName?.SourceKind);
            Assert.Equal("A Grande Floresta Rak'tika", cachedPlaceName?.TranslatedName);
            Assert.Equal(MapTextSourceKind.Weather, cachedWeather?.SourceKind);
            Assert.Equal("Vento Umbral", cachedWeather?.TranslatedName);
        }
        finally
        {
            ReferenceTextCacheRegistry.MapTexts.Clear();
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures invalid source-sheet discriminators are rejected by both
    ///     the application persistence guard and the database constraint.
    /// </summary>
    [Fact]
    public void MapTexts_InvalidSourceKind_IsRejected()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using var context = new EchoglossianDbContext(configDir);
            context.Database.Migrate();
            var payload = new ReferenceTextCanonicalPayload
            {
                ReferenceKind = "Invalid",
                ReferenceId = 3,
                Name = "Invalid map text",
            };
            var row = ReferenceTextPersistenceHelper
                .CreateCanonicalRow<MapText>(
                    "en",
                    "pt-BR",
                    0,
                    "7.4",
                    payload);
            row.SourceKind = 0;

            Assert.False(
                ReferenceTextPersistenceHelper.IsValidForPersistence(row));
            context.MapTexts.Add(row);
            Assert.Throws<DbUpdateException>(() => context.SaveChanges());
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Creates one canonical payload for a map-domain sheet row.
    /// </summary>
    /// <param name="sourceKind">The canonical source-sheet family.</param>
    /// <param name="referenceId">The source sheet RowId.</param>
    /// <param name="name">The canonical name.</param>
    /// <param name="description">The canonical description.</param>
    /// <param name="translatedName">The translated name.</param>
    /// <param name="translatedDescription">The translated description.</param>
    /// <param name="namePrepositional">The canonical prepositional name.</param>
    /// <param name="translatedNamePrepositional">The translated prepositional name.</param>
    /// <returns>The canonical reference-text payload.</returns>
    private static ReferenceTextCanonicalPayload CreatePayload(
        MapTextSourceKind sourceKind,
        uint referenceId,
        string name,
        string? description = null,
        string? translatedName = null,
        string? translatedDescription = null,
        string? namePrepositional = null,
        string? translatedNamePrepositional = null)
    {
        return new ReferenceTextCanonicalPayload
        {
            ReferenceKind = sourceKind.ToString(),
            ReferenceId = referenceId,
            Name = name,
            Description = description,
            TranslatedName = translatedName,
            TranslatedDescription = translatedDescription,
            NamePrepositional = namePrepositional,
            TranslatedNamePrepositional = translatedNamePrepositional,
        };
    }

    /// <summary>
    ///     Creates one complete translated map-domain row.
    /// </summary>
    /// <param name="sourceKind">The canonical source-sheet family.</param>
    /// <param name="translatedPayload">The payload with translated fields.</param>
    /// <returns>The canonical map-domain row.</returns>
    private static MapText CreateTranslatedRow(
        MapTextSourceKind sourceKind,
        ReferenceTextCanonicalPayload translatedPayload)
    {
        var originalPayload = new ReferenceTextCanonicalPayload
        {
            ReferenceKind = translatedPayload.ReferenceKind,
            ReferenceId = translatedPayload.ReferenceId,
            Name = translatedPayload.Name,
            Description = translatedPayload.Description,
            NamePrepositional = translatedPayload.NamePrepositional,
        };
        return MapTextPersistenceHelper.CreateCanonicalRow(
            sourceKind,
            "en",
            "pt-BR",
            0,
            "7.4",
            originalPayload,
            translatedPayload);
    }

    /// <summary>
    ///     Creates one temporary plugin configuration directory.
    /// </summary>
    /// <returns>The temporary directory path.</returns>
    private static string CreateTempConfigDir()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "EchoglossianTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>
    ///     Deletes one temporary test directory when possible.
    /// </summary>
    /// <param name="directory">The temporary directory.</param>
    private static void TryDeleteDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

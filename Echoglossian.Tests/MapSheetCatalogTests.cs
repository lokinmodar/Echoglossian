// <copyright file="MapSheetCatalogTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.Helpers;

using Dalamud.Game;

using Xunit;

using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Tests;

/// <summary>
///     Covers the sheet relation graph and immutable map catalog contract.
/// </summary>
public sealed class MapSheetCatalogTests
{
    /// <summary>
    ///     Ensures every documented relation family contributes typed
    ///     identities to the selected map and current territory contexts.
    /// </summary>
    [Fact]
    public void Build_AllRelationFamilies_AreAvailableToMapContext()
    {
        var builder = new MapSheetCatalogBuilder();
        builder.AddMap(100, 10, 1, 2, 3);
        builder.AddTerritory(10, 100, 500, 4, 5, 6);
        builder.AddAetheryte(20, 100, 10, 7, 8);
        builder.AddMarker(1, 100, 9);
        builder.AddMarker(2, 100, 10);
        builder.AddMarker(3, 20, 11);
        builder.AddMarker(4, 12, 13);
        builder.AddSymbol(14);
        builder.AddWeatherRate(500, [21, 22]);

        foreach (var referenceId in Enumerable.Range(1, 14)
                     .Select(static value => (uint)value))
        {
            builder.AddSource(
                MapTextSourceKind.PlaceName,
                referenceId,
                $"Place {referenceId}",
                null);
        }

        builder.AddSource(MapTextSourceKind.Weather, 21, "Fair Skies", null);
        builder.AddSource(MapTextSourceKind.Weather, 22, "Clouds", null);

        var catalog = builder.Build("en", "7.4");
        var identities = catalog.GetContextIdentities(100, 0);

        Assert.Equal(
            Enumerable.Range(1, 14).Select(static value => (uint)value),
            identities
                .Where(identity =>
                    identity.SourceKind == MapTextSourceKind.PlaceName)
                .Select(identity => identity.ReferenceId));
        Assert.Equal(
            new uint[] { 21, 22 },
            identities
                .Where(identity =>
                    identity.SourceKind == MapTextSourceKind.Weather)
                .Select(identity => identity.ReferenceId));
        Assert.Equal(
            identities,
            catalog.GetContextIdentities(0, 10));
    }

    /// <summary>
    ///     Ensures PlaceName variants remain sheet-owned canonical input and
    ///     the source family participates in the stable source hash.
    /// </summary>
    [Fact]
    public void PlaceNameSource_NameNoArticle_BecomesSecondaryCanonicalField()
    {
        var source = new MapTextCanonicalSource(
            new MapTextIdentity(MapTextSourceKind.PlaceName, 7),
            "der Finsterwald",
            "Finsterwald",
            "im Finsterwald");

        var payload = source.ToPayload();

        Assert.Equal("PlaceName", payload.ReferenceKind);
        Assert.Equal(7U, payload.ReferenceId);
        Assert.Equal("der Finsterwald", payload.Name);
        Assert.Equal("Finsterwald", payload.Description);
        Assert.Equal("im Finsterwald", payload.NamePrepositional);
        Assert.NotEqual(
            payload.ComputeSourceContentHash(),
            new ReferenceTextCanonicalPayload
            {
                ReferenceKind = MapTextSourceKind.Weather.ToString(),
                ReferenceId = payload.ReferenceId,
                Name = payload.Name,
                Description = payload.Description,
            }.ComputeSourceContentHash());
    }

    /// <summary>
    ///     Ensures a world-teleport destination resolves its stable Aetheryte
    ///     row plus the related map and territory PlaceName identities.
    /// </summary>
    [Fact]
    public void GetAetheryteIdentities_UsesStableSheetRelations()
    {
        var builder = new MapSheetCatalogBuilder();
        builder.AddMap(100, 10, 1);
        builder.AddTerritory(10, 100, 0, 2, 3);
        builder.AddAetheryte(20, 100, 10, 4, 5);
        foreach (var referenceId in Enumerable.Range(1, 5)
                     .Select(static value => (uint)value))
        {
            builder.AddSource(
                MapTextSourceKind.PlaceName,
                referenceId,
                $"Place {referenceId}",
                null);
        }

        var catalog = builder.Build("en", "7.4");

        Assert.Equal(
            Enumerable.Range(1, 5).Select(static value => (uint)value),
            catalog.GetAetheryteIdentities(20)
                .Select(identity => identity.ReferenceId));
        Assert.Empty(catalog.GetAetheryteIdentities(999));
    }

    /// <summary>
    ///     Ensures the third PlaceName string is canonical input only when the
    ///     original game client language is German.
    /// </summary>
    /// <param name="sourceLanguage">The original game client language.</param>
    /// <param name="expected">The expected canonical prepositional form.</param>
    [Theory]
    [InlineData(ClientLanguage.German, "im Finsterwald")]
    [InlineData(ClientLanguage.English, null)]
    [InlineData(ClientLanguage.French, null)]
    [InlineData(ClientLanguage.Japanese, null)]
    public void SelectMapPlaceNamePrepositional_UsesGermanSourceOnly(
        ClientLanguage sourceLanguage,
        string? expected)
    {
        Assert.Equal(
            expected,
            PluginEntry.SelectMapPlaceNamePrepositional(
                sourceLanguage,
                "  im Finsterwald  "));
    }

    /// <summary>
    ///     Ensures map prefetch follows every sheet-backed map consumer toggle.
    /// </summary>
    [Fact]
    public void ShouldPrefetchMapReferenceTexts_UsesMapConsumerToggles()
    {
        Assert.False(PluginEntry.ShouldPrefetchMapReferenceTexts(new Config()));
        Assert.True(PluginEntry.ShouldPrefetchMapReferenceTexts(
            new Config { TranslateAreaMap = true }));
        Assert.True(PluginEntry.ShouldPrefetchMapReferenceTexts(
            new Config { TranslateAethernetWindow = true }));
        Assert.True(PluginEntry.ShouldPrefetchMapReferenceTexts(
            new Config { TranslateTeleportWindow = true }));
        Assert.True(PluginEntry.ShouldPrefetchMapReferenceTexts(
            new Config { TranslateAreaToast = true }));
    }

    /// <summary>
    ///     Ensures map cache publication has its own revision and does not
    ///     force unrelated aggregate reference-text consumers to repaint.
    /// </summary>
    [Fact]
    public void MapTextPublication_UsesDedicatedRevision()
    {
        ReferenceTextCacheRegistry.MapTexts.Clear();
        var aggregateRevision = ReferenceTextCacheRegistry.Revision;
        var mapRevision = ReferenceTextCacheRegistry.MapTexts.Revision;

        ReferenceTextCacheRegistry.MapTexts.Update(new MapText
        {
            SourceKind = MapTextSourceKind.PlaceName,
            ReferenceId = 1,
            OriginalName = "Limsa Lominsa",
            OriginalLang = "en",
            TranslatedName = "Limsa Lominsa",
            TranslationLang = "pt-BR",
            TranslationEngine = 0,
            GameVersion = "7.4",
            SourceContentHash = "hash",
        });

        Assert.True(ReferenceTextCacheRegistry.MapTexts.Revision > mapRevision);
        Assert.Equal(aggregateRevision, ReferenceTextCacheRegistry.Revision);
        ReferenceTextCacheRegistry.MapTexts.Clear();
    }
}

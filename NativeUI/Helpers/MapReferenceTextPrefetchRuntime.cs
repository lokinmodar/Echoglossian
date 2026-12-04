// <copyright file="MapReferenceTextPrefetchRuntime.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using AetheryteSheet = Lumina.Excel.Sheets.Aetheryte;
using MapMarkerSheet = Lumina.Excel.Sheets.MapMarker;
using MapSheet = Lumina.Excel.Sheets.Map;
using MapSymbolSheet = Lumina.Excel.Sheets.MapSymbol;
using PlaceNameSheet = Lumina.Excel.Sheets.PlaceName;
using TerritoryTypeSheet = Lumina.Excel.Sheets.TerritoryType;
using WeatherRateSheet = Lumina.Excel.Sheets.WeatherRate;
using WeatherSheet = Lumina.Excel.Sheets.Weather;

namespace Echoglossian;

/// <summary>
///     Provides map-domain registrations for the shared reference-text
///     prefetch runtime.
/// </summary>
public unsafe partial class Echoglossian
{
    /// <summary>
    ///     Gets whether map-domain sheet prefetch should run.
    /// </summary>
    /// <returns>True when map translation is enabled.</returns>
    private bool ShouldPrefetchMapReferenceTexts()
    {
        return ShouldPrefetchMapReferenceTexts(this.configuration);
    }

    /// <summary>
    ///     Gets whether map-domain prefetch is enabled by configuration.
    /// </summary>
    /// <param name="configuration">The active plugin configuration.</param>
    /// <returns>True when map translation is enabled.</returns>
    internal static bool ShouldPrefetchMapReferenceTexts(
        Config configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.TranslateAreaMap ||
            configuration.TranslateAethernetWindow ||
            configuration.TranslateTeleportWindow ||
            configuration.TranslateAreaToast;
    }

    /// <summary>
    ///     Collects every PlaceName RowId referenced by map-domain sheets.
    /// </summary>
    /// <param name="referenceIds">The collected PlaceName RowIds.</param>
    /// <returns>True when at least one canonical RowId was collected.</returns>
    private static bool TryCollectMapPlaceNameIds(
        out List<uint> referenceIds)
    {
        referenceIds = [];
        if (!TryGetOrBuildMapSheetCatalog(out var catalog))
        {
            return false;
        }

        referenceIds = catalog
            .GetIdentities(MapTextSourceKind.PlaceName)
            .Select(static identity => identity.ReferenceId)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Collects every Weather RowId referenced by map territories.
    /// </summary>
    /// <param name="referenceIds">The collected Weather RowIds.</param>
    /// <returns>True when at least one canonical RowId was collected.</returns>
    private static bool TryCollectMapWeatherIds(out List<uint> referenceIds)
    {
        referenceIds = [];
        if (!TryGetOrBuildMapSheetCatalog(out var catalog))
        {
            return false;
        }

        referenceIds = catalog
            .GetIdentities(MapTextSourceKind.Weather)
            .Select(static identity => identity.ReferenceId)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Builds one canonical PlaceName payload from the game sheet.
    /// </summary>
    /// <param name="referenceId">The PlaceName RowId.</param>
    /// <param name="payload">The canonical sheet payload.</param>
    /// <returns>True when the row contains a visible canonical name.</returns>
    private static bool TryBuildMapPlaceNamePayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();
        if (!TryGetOrBuildMapSheetCatalog(out var catalog) ||
            !catalog.TryGetSource(
                new MapTextIdentity(
                    MapTextSourceKind.PlaceName,
                    referenceId),
                out var source))
        {
            return false;
        }

        payload = source.ToPayload();
        return !string.IsNullOrWhiteSpace(payload.Name);
    }

    /// <summary>
    ///     Builds one canonical Weather payload from the game sheet.
    /// </summary>
    /// <param name="referenceId">The Weather RowId.</param>
    /// <param name="payload">The canonical sheet payload.</param>
    /// <returns>True when the row contains a visible canonical name.</returns>
    private static bool TryBuildMapWeatherPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();
        if (!TryGetOrBuildMapSheetCatalog(out var catalog) ||
            !catalog.TryGetSource(
                new MapTextIdentity(
                    MapTextSourceKind.Weather,
                    referenceId),
                out var source))
        {
            return false;
        }

        payload = source.ToPayload();
        return !string.IsNullOrWhiteSpace(payload.Name);
    }

    /// <summary>
    ///     Gets or builds the current immutable map sheet catalog.
    /// </summary>
    /// <param name="catalog">The matching catalog.</param>
    /// <returns>True when all required map sheets were available.</returns>
    private static bool TryGetOrBuildMapSheetCatalog(
        out MapSheetCatalog catalog)
    {
        catalog = null!;
        if (!RuntimeLanguageHelper.TryResolveCurrentSourceLanguage(
                out var sourceLanguage))
        {
            return false;
        }

        var gameVersion = GetGameVersion();
        if (MapSheetCatalogRegistry.TryGet(
                sourceLanguage.PersistenceCode,
                gameVersion,
                out catalog))
        {
            return true;
        }

        var language = ClientStateInterface.ClientLanguage;
        var mapSheet = DManager.GetExcelSheet<MapSheet>(language);
        var territorySheet = DManager.GetExcelSheet<TerritoryTypeSheet>(language);
        var markerSheet = DManager.GetSubrowExcelSheet<MapMarkerSheet>(language);
        var symbolSheet = DManager.GetExcelSheet<MapSymbolSheet>(language);
        var aetheryteSheet = DManager.GetExcelSheet<AetheryteSheet>(language);
        var weatherRateSheet = DManager.GetExcelSheet<WeatherRateSheet>(language);
        var placeNameSheet = DManager.GetExcelSheet<PlaceNameSheet>(language);
        var weatherSheet = DManager.GetExcelSheet<WeatherSheet>(language);
        if (mapSheet == null ||
            territorySheet == null ||
            markerSheet == null ||
            symbolSheet == null ||
            aetheryteSheet == null ||
            weatherRateSheet == null ||
            placeNameSheet == null ||
            weatherSheet == null)
        {
            return false;
        }

        var builder = new MapSheetCatalogBuilder();
        foreach (var map in mapSheet)
        {
            builder.AddMap(
                map.RowId,
                map.TerritoryType.RowId,
                map.PlaceNameRegion.RowId,
                map.PlaceName.RowId,
                map.PlaceNameSub.RowId);
        }

        foreach (var territory in territorySheet)
        {
            builder.AddTerritory(
                territory.RowId,
                territory.Map.RowId,
                territory.WeatherRate.RowId,
                territory.PlaceNameRegion.RowId,
                territory.PlaceNameZone.RowId,
                territory.PlaceName.RowId);
        }

        foreach (var aetheryte in aetheryteSheet)
        {
            builder.AddAetheryte(
                aetheryte.RowId,
                aetheryte.Map.RowId,
                aetheryte.Territory.RowId,
                aetheryte.PlaceName.RowId,
                aetheryte.AethernetName.RowId);
        }

        foreach (var symbol in symbolSheet)
        {
            builder.AddSymbol(symbol.PlaceName.RowId);
        }

        foreach (var markerGroup in markerSheet)
        {
            foreach (var marker in markerGroup)
            {
                builder.AddMarker(
                    marker.DataType,
                    marker.DataKey.RowId,
                    marker.PlaceNameSubtext.RowId);
            }
        }

        foreach (var weatherRate in weatherRateSheet)
        {
            builder.AddWeatherRate(
                weatherRate.RowId,
                weatherRate.Weather.Select(
                    static weather => weather.RowId));
        }

        foreach (var referenceId in builder.GetReferencedIds(
                     MapTextSourceKind.PlaceName))
        {
            if (!placeNameSheet.TryGetRow(referenceId, out var row))
            {
                continue;
            }

            builder.AddSource(
                MapTextSourceKind.PlaceName,
                row.RowId,
                NormalizeReferenceText(row.Name.ExtractText()) ?? string.Empty,
                NormalizeReferenceText(row.NameNoArticle.ExtractText()),
                SelectMapPlaceNamePrepositional(
                    language,
                    row.Unknown0.ExtractText()));
        }

        foreach (var referenceId in builder.GetReferencedIds(
                     MapTextSourceKind.Weather))
        {
            if (!weatherSheet.TryGetRow(referenceId, out var row))
            {
                continue;
            }

            builder.AddSource(
                MapTextSourceKind.Weather,
                row.RowId,
                NormalizeReferenceText(row.Name.ExtractText()) ?? string.Empty,
                NormalizeReferenceText(row.Description.ExtractText()));
        }

        catalog = builder.Build(
            sourceLanguage.PersistenceCode,
            gameVersion);
        MapSheetCatalogRegistry.Publish(catalog);
        return catalog.GetIdentities(MapTextSourceKind.PlaceName).Count > 0;
    }

    /// <summary>
    ///     Selects the German-only canonical prepositional PlaceName form.
    /// </summary>
    /// <param name="sourceLanguage">The original game client language.</param>
    /// <param name="candidate">The raw third PlaceName string column.</param>
    /// <returns>
    ///     The normalized prepositional form for German source sheets;
    ///     otherwise, <see langword="null"/>.
    /// </returns>
    internal static string? SelectMapPlaceNamePrepositional(
        ClientLanguage sourceLanguage,
        string? candidate)
    {
        return sourceLanguage == ClientLanguage.German
            ? NormalizeReferenceText(candidate)
            : null;
    }

    /// <summary>
    ///     Creates one canonical PlaceName-backed MapText row.
    /// </summary>
    /// <param name="originalLang">The canonical source language.</param>
    /// <param name="translationLang">The requested target language.</param>
    /// <param name="translationEngine">The translation-engine identifier.</param>
    /// <param name="gameVersion">The captured game version.</param>
    /// <param name="originalPayload">The canonical original payload.</param>
    /// <param name="translatedPayload">The translated payload, when complete.</param>
    /// <returns>The canonical MapText row.</returns>
    private static MapText CreateMapPlaceNameTextRow(
        string originalLang,
        string translationLang,
        int? translationEngine,
        string? gameVersion,
        ReferenceTextCanonicalPayload originalPayload,
        ReferenceTextCanonicalPayload? translatedPayload = null)
    {
        return MapTextPersistenceHelper.CreateCanonicalRow(
            MapTextSourceKind.PlaceName,
            originalLang,
            translationLang,
            translationEngine,
            gameVersion,
            originalPayload,
            translatedPayload);
    }

    /// <summary>
    ///     Creates one canonical Weather-backed MapText row.
    /// </summary>
    /// <param name="originalLang">The canonical source language.</param>
    /// <param name="translationLang">The requested target language.</param>
    /// <param name="translationEngine">The translation-engine identifier.</param>
    /// <param name="gameVersion">The captured game version.</param>
    /// <param name="originalPayload">The canonical original payload.</param>
    /// <param name="translatedPayload">The translated payload, when complete.</param>
    /// <returns>The canonical MapText row.</returns>
    private static MapText CreateMapWeatherTextRow(
        string originalLang,
        string translationLang,
        int? translationEngine,
        string? gameVersion,
        ReferenceTextCanonicalPayload originalPayload,
        ReferenceTextCanonicalPayload? translatedPayload = null)
    {
        return MapTextPersistenceHelper.CreateCanonicalRow(
            MapTextSourceKind.Weather,
            originalLang,
            translationLang,
            translationEngine,
            gameVersion,
            originalPayload,
            translatedPayload);
    }

}

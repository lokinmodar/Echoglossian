// <copyright file="MapSheetCatalog.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian;

/// <summary>
///     Identifies one canonical map-domain sheet row.
/// </summary>
/// <param name="SourceKind">The source-sheet family.</param>
/// <param name="ReferenceId">The stable source-sheet RowId.</param>
internal readonly record struct MapTextIdentity(
    MapTextSourceKind SourceKind,
    uint ReferenceId);

/// <summary>
///     Holds the canonical original fields for one map-domain sheet row.
/// </summary>
/// <param name="Identity">The typed sheet identity.</param>
/// <param name="Name">The primary canonical text.</param>
/// <param name="SecondaryText">
///     The optional secondary canonical text. This is <c>NameNoArticle</c>
///     for PlaceName and <c>Description</c> for Weather.
/// </param>
/// <param name="NamePrepositional">
///     The optional canonical prepositional PlaceName form.
/// </param>
internal sealed record MapTextCanonicalSource(
    MapTextIdentity Identity,
    string Name,
    string? SecondaryText,
    string? NamePrepositional = null)
{
    /// <summary>
    ///     Builds the canonical payload shared by prefetch and cache lookup.
    /// </summary>
    /// <returns>The stable sheet-owned payload.</returns>
    internal ReferenceTextCanonicalPayload ToPayload()
    {
        return new ReferenceTextCanonicalPayload
        {
            ReferenceKind = this.Identity.SourceKind.ToString(),
            ReferenceId = this.Identity.ReferenceId,
            Name = this.Name,
            Description = this.SecondaryText,
            NamePrepositional = this.NamePrepositional,
        };
    }
}

/// <summary>
///     Provides one immutable map-to-canonical-text relation snapshot built
///     from the active client-language sheets.
/// </summary>
internal sealed class MapSheetCatalog
{
    private readonly IReadOnlyDictionary<uint, IReadOnlyList<MapTextIdentity>>
        identitiesByMap;
    private readonly IReadOnlyDictionary<uint, IReadOnlyList<MapTextIdentity>>
        identitiesByTerritory;
    private readonly IReadOnlyDictionary<uint, IReadOnlyList<MapTextIdentity>>
        identitiesByAetheryte;
    private readonly IReadOnlyDictionary<uint, IReadOnlyList<uint>>
        mapsByTerritory;
    private readonly IReadOnlyDictionary<uint, IReadOnlyList<uint>>
        territoriesByMap;
    private readonly IReadOnlyDictionary<uint, (uint MapId, uint TerritoryId)>
        contextsByAetheryte;
    private readonly IReadOnlySet<MapTextIdentity> globalIdentities;
    private readonly IReadOnlyDictionary<MapTextIdentity, MapTextCanonicalSource>
        sources;

    /// <summary>
    ///     Initializes one immutable catalog snapshot.
    /// </summary>
    internal MapSheetCatalog(
        string sourceLanguage,
        string? gameVersion,
        IReadOnlyDictionary<uint, IReadOnlyList<MapTextIdentity>> identitiesByMap,
        IReadOnlyDictionary<uint, IReadOnlyList<MapTextIdentity>> identitiesByTerritory,
        IReadOnlyDictionary<uint, IReadOnlyList<MapTextIdentity>> identitiesByAetheryte,
        IReadOnlyDictionary<uint, IReadOnlyList<uint>> mapsByTerritory,
        IReadOnlyDictionary<uint, IReadOnlyList<uint>> territoriesByMap,
        IReadOnlyDictionary<uint, (uint MapId, uint TerritoryId)> contextsByAetheryte,
        IReadOnlySet<MapTextIdentity> globalIdentities,
        IReadOnlyDictionary<MapTextIdentity, MapTextCanonicalSource> sources)
    {
        this.SourceLanguage = sourceLanguage;
        this.GameVersion = gameVersion;
        this.identitiesByMap = identitiesByMap;
        this.identitiesByTerritory = identitiesByTerritory;
        this.identitiesByAetheryte = identitiesByAetheryte;
        this.mapsByTerritory = mapsByTerritory;
        this.territoriesByMap = territoriesByMap;
        this.contextsByAetheryte = contextsByAetheryte;
        this.globalIdentities = globalIdentities;
        this.sources = sources;
    }

    /// <summary>Gets the captured source-language persistence code.</summary>
    internal string SourceLanguage { get; }

    /// <summary>Gets the captured game version.</summary>
    internal string? GameVersion { get; }

    /// <summary>
    ///     Gets every typed identity for one source family.
    /// </summary>
    /// <param name="sourceKind">The required source family.</param>
    /// <returns>The sorted identities present in the catalog.</returns>
    internal IReadOnlyList<MapTextIdentity> GetIdentities(
        MapTextSourceKind sourceKind)
    {
        return this.sources.Keys
            .Where(identity => identity.SourceKind == sourceKind)
            .OrderBy(identity => identity.ReferenceId)
            .ToArray();
    }

    /// <summary>
    ///     Gets the identities applicable to one selected map or current
    ///     territory without reading game sheets.
    /// </summary>
    /// <param name="mapId">The selected or current Map RowId.</param>
    /// <param name="territoryId">The current TerritoryType RowId, when applicable.</param>
    /// <returns>The stable typed identities for the requested context.</returns>
    internal IReadOnlyList<MapTextIdentity> GetContextIdentities(
        uint mapId,
        uint territoryId)
    {
        var identities = new HashSet<MapTextIdentity>(this.globalIdentities);
        var mapIds = new HashSet<uint>();
        var territoryIds = new HashSet<uint>();
        if (mapId != 0)
        {
            mapIds.Add(mapId);
            AddValues(this.territoriesByMap, mapId, territoryIds);
        }

        if (territoryId != 0)
        {
            territoryIds.Add(territoryId);
            AddValues(this.mapsByTerritory, territoryId, mapIds);
        }

        foreach (var resolvedMapId in mapIds.ToArray())
        {
            AddValues(this.territoriesByMap, resolvedMapId, territoryIds);
        }

        foreach (var resolvedTerritoryId in territoryIds.ToArray())
        {
            AddValues(this.mapsByTerritory, resolvedTerritoryId, mapIds);
        }

        foreach (var resolvedMapId in mapIds)
        {
            AddValues(this.identitiesByMap, resolvedMapId, identities);
        }

        foreach (var resolvedTerritoryId in territoryIds)
        {
            AddValues(
                this.identitiesByTerritory,
                resolvedTerritoryId,
                identities);
        }

        return identities
            .Where(this.sources.ContainsKey)
            .OrderBy(identity => identity.SourceKind)
            .ThenBy(identity => identity.ReferenceId)
            .ToArray();
    }

    /// <summary>
    ///     Gets the canonical PlaceName identities owned by one teleport
    ///     destination and its map and territory context.
    /// </summary>
    /// <param name="aetheryteId">The stable Aetheryte RowId.</param>
    /// <returns>The sorted PlaceName identities for the destination.</returns>
    internal IReadOnlyList<MapTextIdentity> GetAetheryteIdentities(
        uint aetheryteId)
    {
        var identities = new HashSet<MapTextIdentity>();
        AddValues(this.identitiesByAetheryte, aetheryteId, identities);
        if (this.contextsByAetheryte.TryGetValue(
                aetheryteId,
                out var context))
        {
            identities.UnionWith(this.GetContextIdentities(
                context.MapId,
                context.TerritoryId));
        }

        return identities
            .Where(identity =>
                identity.SourceKind == MapTextSourceKind.PlaceName &&
                this.sources.ContainsKey(identity))
            .OrderBy(identity => identity.ReferenceId)
            .ToArray();
    }

    /// <summary>
    ///     Tries to get one canonical sheet source.
    /// </summary>
    /// <param name="identity">The typed sheet identity.</param>
    /// <param name="source">The canonical source fields.</param>
    /// <returns>True when the sheet row was captured.</returns>
    internal bool TryGetSource(
        MapTextIdentity identity,
        out MapTextCanonicalSource source)
    {
        return this.sources.TryGetValue(identity, out source!);
    }

    /// <summary>
    ///     Gets whether this snapshot matches the current runtime scope.
    /// </summary>
    /// <param name="sourceLanguage">The current source-language code.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <returns>True when the catalog is safe for this runtime scope.</returns>
    internal bool Matches(string sourceLanguage, string? gameVersion)
    {
        return RuntimeLanguageHelper.LanguagesMatch(
                   this.SourceLanguage,
                   sourceLanguage) &&
               (string.IsNullOrWhiteSpace(gameVersion) ||
                string.IsNullOrWhiteSpace(this.GameVersion) ||
                string.Equals(
                    this.GameVersion,
                    gameVersion,
                    StringComparison.Ordinal));
    }

    private static void AddValues<TValue>(
        IReadOnlyDictionary<uint, IReadOnlyList<TValue>> source,
        uint key,
        ISet<TValue> destination)
    {
        if (!source.TryGetValue(key, out var values))
        {
            return;
        }

        foreach (var value in values)
        {
            destination.Add(value);
        }
    }
}

/// <summary>
///     Builds map-domain relations using stable RowIds before publishing one
///     immutable catalog.
/// </summary>
internal sealed class MapSheetCatalogBuilder
{
    private readonly Dictionary<uint, HashSet<MapTextIdentity>> identitiesByMap = [];
    private readonly Dictionary<uint, HashSet<MapTextIdentity>> identitiesByTerritory = [];
    private readonly Dictionary<uint, HashSet<MapTextIdentity>> identitiesByAetheryte = [];
    private readonly Dictionary<uint, HashSet<uint>> mapsByTerritory = [];
    private readonly Dictionary<uint, HashSet<uint>> territoriesByMap = [];
    private readonly Dictionary<uint, (uint MapId, uint TerritoryId)>
        aetheryteContexts = [];
    private readonly Dictionary<uint, HashSet<uint>> territoriesByWeatherRate = [];
    private readonly HashSet<MapTextIdentity> globalIdentities = [];
    private readonly Dictionary<MapTextIdentity, MapTextCanonicalSource> sources = [];

    /// <summary>Adds one Map relation row.</summary>
    internal void AddMap(
        uint mapId,
        uint territoryId,
        params uint[] placeNameIds)
    {
        this.LinkMapAndTerritory(mapId, territoryId);
        this.AddPlaceNames(this.identitiesByMap, mapId, placeNameIds);
    }

    /// <summary>Adds one TerritoryType relation row.</summary>
    internal void AddTerritory(
        uint territoryId,
        uint mapId,
        uint weatherRateId,
        params uint[] placeNameIds)
    {
        this.LinkMapAndTerritory(mapId, territoryId);
        this.AddPlaceNames(
            this.identitiesByTerritory,
            territoryId,
            placeNameIds);
        AddValue(
            this.territoriesByWeatherRate,
            weatherRateId,
            territoryId);
    }

    /// <summary>Adds one Aetheryte relation row.</summary>
    internal void AddAetheryte(
        uint aetheryteId,
        uint mapId,
        uint territoryId,
        params uint[] placeNameIds)
    {
        if (aetheryteId != 0)
        {
            this.aetheryteContexts[aetheryteId] = (mapId, territoryId);
        }

        this.LinkMapAndTerritory(mapId, territoryId);
        this.AddPlaceNames(
            this.identitiesByAetheryte,
            aetheryteId,
            placeNameIds);
        this.AddPlaceNames(this.identitiesByMap, mapId, placeNameIds);
        this.AddPlaceNames(
            this.identitiesByTerritory,
            territoryId,
            placeNameIds);
    }

    /// <summary>Adds one MapMarker relation row.</summary>
    internal void AddMarker(
        byte dataType,
        uint dataKey,
        uint placeNameSubtextId)
    {
        switch (dataType)
        {
            case 1:
            case 2:
                this.AddPlaceNames(
                    this.identitiesByMap,
                    dataKey,
                    placeNameSubtextId);
                break;
            case 3 when this.aetheryteContexts.TryGetValue(
                dataKey,
                out var context):
                this.AddPlaceNames(
                    this.identitiesByMap,
                    context.MapId,
                    placeNameSubtextId);
                this.AddPlaceNames(
                    this.identitiesByTerritory,
                    context.TerritoryId,
                    placeNameSubtextId);
                break;
            case 4:
                this.AddGlobalPlaceName(dataKey);
                this.AddGlobalPlaceName(placeNameSubtextId);
                break;
            default:
                this.AddGlobalPlaceName(placeNameSubtextId);
                break;
        }
    }

    /// <summary>Adds one MapSymbol PlaceName relation.</summary>
    internal void AddSymbol(uint placeNameId)
    {
        this.AddGlobalPlaceName(placeNameId);
    }

    /// <summary>Adds the Weather rows referenced by one WeatherRate.</summary>
    internal void AddWeatherRate(
        uint weatherRateId,
        IEnumerable<uint> weatherIds)
    {
        if (weatherRateId == 0 ||
            !this.territoriesByWeatherRate.TryGetValue(
                weatherRateId,
                out var territoryIds))
        {
            return;
        }

        var identities = weatherIds
            .Where(id => id != 0)
            .Select(id => new MapTextIdentity(
                MapTextSourceKind.Weather,
                id))
            .ToArray();
        foreach (var territoryId in territoryIds)
        {
            foreach (var identity in identities)
            {
                AddValue(
                    this.identitiesByTerritory,
                    territoryId,
                    identity);
            }
        }
    }

    /// <summary>Adds one canonical sheet source.</summary>
    internal void AddSource(
        MapTextSourceKind sourceKind,
        uint referenceId,
        string name,
        string? secondaryText,
        string? namePrepositional = null)
    {
        if (referenceId == 0 || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var identity = new MapTextIdentity(sourceKind, referenceId);
        this.sources[identity] = new MapTextCanonicalSource(
            identity,
            name,
            string.Equals(name, secondaryText, StringComparison.Ordinal)
                ? null
                : secondaryText,
            string.Equals(name, namePrepositional, StringComparison.Ordinal)
                ? null
                : namePrepositional);
    }

    /// <summary>
    ///     Gets the distinct RowIds referenced by the accumulated relation
    ///     graph for one source family.
    /// </summary>
    /// <param name="sourceKind">The source-sheet family.</param>
    /// <returns>The sorted referenced RowIds.</returns>
    internal IReadOnlyList<uint> GetReferencedIds(
        MapTextSourceKind sourceKind)
    {
        return this.identitiesByMap.Values
            .Concat(this.identitiesByTerritory.Values)
            .SelectMany(static identities => identities)
            .Concat(this.globalIdentities)
            .Where(identity => identity.SourceKind == sourceKind)
            .Select(identity => identity.ReferenceId)
            .Distinct()
            .OrderBy(static id => id)
            .ToArray();
    }

    /// <summary>Builds the immutable catalog snapshot.</summary>
    internal MapSheetCatalog Build(
        string sourceLanguage,
        string? gameVersion)
    {
        return new MapSheetCatalog(
            sourceLanguage,
            gameVersion,
            Freeze(this.identitiesByMap),
            Freeze(this.identitiesByTerritory),
            Freeze(this.identitiesByAetheryte),
            Freeze(this.mapsByTerritory),
            Freeze(this.territoriesByMap),
            this.aetheryteContexts.ToDictionary(),
            this.globalIdentities.ToHashSet(),
            this.sources.ToDictionary());
    }

    private void LinkMapAndTerritory(uint mapId, uint territoryId)
    {
        AddValue(this.mapsByTerritory, territoryId, mapId);
        AddValue(this.territoriesByMap, mapId, territoryId);
    }

    private void AddPlaceNames(
        IDictionary<uint, HashSet<MapTextIdentity>> destination,
        uint contextId,
        params uint[] referenceIds)
    {
        foreach (var referenceId in referenceIds)
        {
            AddValue(
                destination,
                contextId,
                new MapTextIdentity(
                    MapTextSourceKind.PlaceName,
                    referenceId));
        }
    }

    private void AddGlobalPlaceName(uint referenceId)
    {
        if (referenceId != 0)
        {
            this.globalIdentities.Add(new MapTextIdentity(
                MapTextSourceKind.PlaceName,
                referenceId));
        }
    }

    private static void AddValue<TValue>(
        IDictionary<uint, HashSet<TValue>> destination,
        uint key,
        TValue value)
    {
        if (key == 0 || EqualityComparer<TValue>.Default.Equals(value, default!))
        {
            return;
        }

        if (!destination.TryGetValue(key, out var values))
        {
            values = [];
            destination[key] = values;
        }

        values.Add(value);
    }

    private static IReadOnlyDictionary<uint, IReadOnlyList<TValue>> Freeze<TValue>(
        IReadOnlyDictionary<uint, HashSet<TValue>> source)
    {
        return source.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<TValue>)pair.Value.ToArray());
    }
}

/// <summary>
///     Publishes the current immutable map catalog for cache-only addon use.
/// </summary>
internal static class MapSheetCatalogRegistry
{
    private static MapSheetCatalog? current;

    /// <summary>Publishes one complete immutable catalog.</summary>
    internal static void Publish(MapSheetCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Volatile.Write(ref current, catalog);
    }

    /// <summary>Clears the published catalog.</summary>
    internal static void Clear()
    {
        Volatile.Write(ref current, null);
    }

    /// <summary>Gets the catalog matching one runtime scope.</summary>
    internal static bool TryGet(
        string sourceLanguage,
        string? gameVersion,
        out MapSheetCatalog catalog)
    {
        var snapshot = Volatile.Read(ref current);
        if (snapshot == null || !snapshot.Matches(sourceLanguage, gameVersion))
        {
            catalog = null!;
            return false;
        }

        catalog = snapshot;
        return true;
    }
}

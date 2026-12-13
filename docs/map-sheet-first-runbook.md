<!--
Copyright (c) lokinmodar. All rights reserved.
Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
-->

# Map sheet-first operational runbook

## Purpose

Use this runbook to diagnose `AreaMap`, MiniMap, `_NaviMap`, the full Teleport
Window, and TeleportTown translation behavior after the sheet-first migration.
It preserves the expected ownership boundaries, evidence sources, database
checks, and user-test gate.

Read the [map sheet-first architecture](map-sheet-first-flow.md) before changing
the entity, cache, prefetch runtime, or native presentation handler.

## Expected behavior

- Opening, panning, zooming, or refreshing a map does not create a provider
  call.
- Browsing a different full map changes the `AreaMap` context to
  `AgentMap.SelectedMapId`.
- Opening a different full map does not change the MiniMap context.
- TeleportTown uses the destination identities in `AgentTelepotTown`, including
  destinations outside the player's current map.
- The full Teleport Window uses `AgentTeleport.AetheryteList` and resolves each
  stable Aetheryte RowId through the map catalog.
- Teleport fees, gil totals, ticket counts, estate labels, and fixed `Addon`
  sheet UI labels remain game-owned when they do not match a PlaceName.
- MiniMap weather resolves from `WeatherRate` and `Weather` for the current
  territory.
- A completed translation appears after its `maptexts` row commits and the
  cache revision changes.
- Missing, incomplete, or ambiguous values stay in the game's original text.
- Plugin reload can recognize committed translated values without treating
  them as new originals.
- `stringarraydatas` map rows remain untouched historical data and do not
  participate in the new lookup.

## Evidence sources

Inspect evidence in this order:

1. Read `<PluginConfigDirectory>\Echoglossian.log`.
2. Query `<PluginConfigDirectory>\Echoglossian.db`.
3. Use the map sheet audit for source coverage.
4. Use `/egloaddonprobe AreaMap`, `/egloaddonprobe _NaviMap`,
   `/egloaddonprobe Teleport`, or `/egloaddonprobe TelepotTown` only when
   native discovery remains unclear.
5. Read `dalamud.log` only for cross-plugin, launcher, or native crash context.

Do not add permanent per-frame logs. Any temporary map diagnostic must use
`PluginRuntimeLog`, include the consumer and stable map identity, and apply a
rate limit.

## Log expectations

Background work may log a reference-text origin such as:

```text
ReferenceText/MapPlaceNamePrefetch/<row-id>/Fields
ReferenceText/MapWeatherPrefetch/<row-id>/Fields
```

The following origins indicate an architectural regression after migration:

```text
AreaMap provider call
_NaviMap provider call
TelepotTown provider call
Teleport provider call
MapSurface translation queued from addon lifecycle
```

One sheet row may translate once per valid source, target, engine, source-hash,
and version policy. Repeated calls for the same identity require investigation.

## Database checks

Run these read-only queries against a copy or read-only connection to the
plugin database.

### Count rows by source sheet

```sql
SELECT SourceKind, COUNT(*) AS RowCount
FROM maptexts
GROUP BY SourceKind
ORDER BY SourceKind;
```

Expected `SourceKind` values:

- `1`: `PlaceName`
- `2`: `Weather`

### Find incomplete translations

```sql
SELECT SourceKind,
       ReferenceId,
       OriginalName,
       OriginalDescription,
       OriginalNamePrepositional,
       TranslatedName,
       TranslatedDescription,
       TranslatedNamePrepositional,
       TranslationLang,
       TranslationEngine,
       GameVersion
FROM maptexts
WHERE TranslatedName IS NULL
   OR TRIM(TranslatedName) = ''
   OR (
       OriginalDescription IS NOT NULL
       AND TRIM(OriginalDescription) <> ''
       AND (
           TranslatedDescription IS NULL
           OR TRIM(TranslatedDescription) = ''
       )
   )
   OR (
       OriginalNamePrepositional IS NOT NULL
       AND TRIM(OriginalNamePrepositional) <> ''
       AND (
           TranslatedNamePrepositional IS NULL
           OR TRIM(TranslatedNamePrepositional) = ''
       )
   )
ORDER BY SourceKind, ReferenceId;
```

`OriginalNamePrepositional` and `TranslatedNamePrepositional` are expected only
for rows whose `OriginalLang` is `de`. The field belongs to the German
`PlaceName` source shape and is not canonical input for other client languages.

### Find invalid non-German prepositional rows

```sql
SELECT SourceKind,
       ReferenceId,
       OriginalLang,
       OriginalNamePrepositional,
       TranslatedNamePrepositional,
       GameVersion
FROM maptexts
WHERE OriginalLang <> 'de'
  AND (
      OriginalNamePrepositional IS NOT NULL
      OR TranslatedNamePrepositional IS NOT NULL
  )
ORDER BY OriginalLang, SourceKind, ReferenceId;
```

Expected result: zero rows.

### Find duplicate canonical identities

```sql
SELECT SourceKind,
       ReferenceId,
       OriginalLang,
       TranslationLang,
       TranslationEngine,
       GameVersion,
       SourceContentHash,
       COUNT(*) AS DuplicateCount
FROM maptexts
GROUP BY SourceKind,
         ReferenceId,
         OriginalLang,
         TranslationLang,
         TranslationEngine,
         GameVersion,
         SourceContentHash
HAVING COUNT(*) > 1
ORDER BY DuplicateCount DESC;
```

### Detect translated output stored as an original

This query finds exact cross-row collisions for review. A collision is not
proof of contamination because two languages can share a spelling.

```sql
SELECT original.SourceKind,
       original.ReferenceId AS OriginalReferenceId,
       original.OriginalName,
       translated.ReferenceId AS TranslationReferenceId,
       translated.TranslatedName
FROM maptexts AS original
JOIN maptexts AS translated
  ON original.OriginalName = translated.TranslatedName
 AND original.Id <> translated.Id
WHERE original.OriginalName IS NOT NULL
  AND TRIM(original.OriginalName) <> ''
ORDER BY original.SourceKind, original.ReferenceId;
```

Always confirm suspicious rows against the source-language game sheet. Never
delete or rewrite user rows as part of diagnosis without explicit approval.

## Failure matrix

| Symptom | Likely boundary failure | First check |
| --- | --- | --- |
| Provider calls repeat while panning | Viewport or node content entered the canonical identity | Compare `SourceContentHash` and provider origin across the same `SourceKind + RowId` |
| Full-map labels apply only sometimes | Wrong selected-map context or cache revision is not triggering reapply | Log `SelectedMapId`, catalog identity count, and map-cache revision once per change |
| MiniMap follows a browsed remote map | MiniMap used `SelectedMapId` | Confirm it uses `CurrentMapId` or `ClientState.MapId` |
| Teleport translates only the current territory | Consumer ignored `AgentTeleport.AetheryteList` | Check the stable Aetheryte RowIds and catalog joins in the identity scope |
| Teleport mutates fees or fixed labels | Non-PlaceName text escaped the canonical lookup | Confirm only complete `MapText` pairs are applied and numeric or `Addon` sheet text has no match |
| FPS collapses while Teleport is open | A refresh callback entered global string-array or full node-tree scanning | Confirm `PreSetup` and `PreRefresh` use the local AtkValue fast path and steady-state `PreDraw` returns without a pending payload or cache change |
| TeleportTown translates only current-map destinations | Consumer ignored cross-map `AgentTelepotTownData.Entries` | Check entry map, territory, and PlaceName identities in the lookup scope |
| TeleportTown never registers | The user-facing name was used instead of the runtime typo | Confirm the registered addon name is `TelepotTown` |
| Weather never translates | `WeatherRate` references were not collected | Check the current `TerritoryType.WeatherRate` and cached `Weather` IDs |
| Aetheryte or marker labels are missing | `MapMarker.DataType/DataKey` resolution is incomplete | Verify cases 1, 2, 3, and 4 plus `PlaceNameSubtext` |
| Translated text becomes a new original | Live UI text reached persistence | Search for callback calls to translation, DB helpers, or canonical row factories |
| Translation appears before commit | Cache publication escaped the coordinator completion | Trace the publication callback and generation guard |
| Old text is restored over current text | Mutation ownership is too broad | Require exact applied value and active consumer generation before restore |

## Runtime diagnostic snapshot

When limited diagnostics are necessary, capture one record only when the
identity or cache revision changes. Include:

- consumer: `AreaMap`, `_NaviMap`, `Teleport`, or `TelepotTown`
- selected map ID
- current map ID
- client-state map ID
- territory type ID
- translation scope
- game version
- map-cache revision
- catalog identity count
- matched, unmatched, and ambiguous visible-value counts
- native mutation count

Do not log every visible string by default. Put detailed strings in a
purpose-built, line-capped diagnostic dump only when the investigation requires
them.

## Automated validation

Run the standard checks from the issue worktree:

```powershell
dotnet build Echoglossian.slnx -c Debug --no-restore
dotnet test Echoglossian.Tests\Echoglossian.Tests.csproj -c Debug --no-build
dotnet build Echoglossian.Mock.Tests\Echoglossian.Mock.Tests.csproj -c Debug --no-restore
dotnet test Echoglossian.Mock.Tests\Echoglossian.Mock.Tests.csproj -c Debug --no-build -p:VSTestMaxCpuCount=1
.\scripts\audit-sync-db-hotpaths.ps1
```

Required focused coverage:

- canonical hash separates `PlaceName` and `Weather` with the same RowId
- relation-sheet collection includes every documented link
- prior-version promotion requires unchanged source content
- cache publication follows successful commit
- generation cancellation blocks stale publication
- `AreaMap` selects `SelectedMapId`
- MiniMap selects `CurrentMapId` or `ClientState.MapId`
- Teleport scopes lookup from `AgentTeleport.AetheryteList`
- Teleport startup wiring uses the exact `Teleport` runtime name
- Teleport leaves fees and non-PlaceName labels unchanged
- Teleport uses setup and refresh `AtkValues` without a steady-state node scan
- TeleportTown scopes lookup from `AgentTelepotTownData.Entries`
- TeleportTown startup wiring uses the exact `TelepotTown` runtime name
- ambiguous text remains untouched
- neither callback can call a provider or persistence helper
- overlay-only mode performs no native mutation

## In-game gate

Use the exact Debug DLL reported for the tested commit.

1. Open and close `AreaMap` repeatedly.
2. Pan and zoom without changing the selected map.
3. Browse maps outside the current territory.
4. Return to the current territory map.
5. Move across adjacent territory boundaries.
6. Check region, zone, subarea, aetheryte, marker, and service labels.
7. Check MiniMap labels while a remote full map is open.
8. Check at least two MiniMap weather states.
9. Open the full Teleport Window and check area, Aetheryte, and region labels.
10. Change Teleport tabs, favorites, and scroll position, then confirm fees,
    balances, ticket counts, and fixed labels remain unchanged.
11. Compare FPS before opening Teleport, while it is idle, while scrolling, and
    while changing tabs. Steady-state FPS must remain near the closed-window
    baseline.
12. Open TeleportTown at a city Aetheryte and check destination labels.
13. Check a town Aethernet whose destinations span more than one map.
14. Reload the plugin while translated map text is visible.
15. Confirm that provider-call counts do not increase from map interaction.
16. Confirm that no new `stringarraydatas` rows are created by map interaction.
17. Confirm that `maptexts` growth corresponds only to bounded sheet prefetch.

Stop at this gate. Do not merge, tag, release, or update
`DalamudPluginsD17` without explicit authorization.

## Change checklist

Before changing this flow, answer each question in the pull request:

- Which sheet owns the canonical original?
- Which stable identity reaches the database and cache?
- Can panning, zooming, repaint, or node recreation change that identity?
- Does any addon callback call the database, provider, or persistence writer?
- Does cache publication happen only after commit?
- Which generation and shutdown token owns the operation?
- Does `AreaMap` still use the selected map?
- Does MiniMap still use the current map?
- Does Teleport use stable Aetheryte RowIds and leave non-PlaceName values
  untouched?
- Does TeleportTown use the native Aethernet entry identities across maps?
- What happens when a visible value is missing or ambiguous?
- Which automated and in-game checks prove the change?

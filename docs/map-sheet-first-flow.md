<!--
Copyright (c) lokinmodar. All rights reserved.
Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
-->

# Map sheet-first translation flow

## Goal

Make game sheets the canonical source for map text. `AreaMap`, `_NaviMap`, the
world destination-list `Teleport` addon, the game's internally named
`TelepotTown` addon, and the `_AreaText` Area Toast must be cache-only
presentation consumers. No map consumer callback may call a translation
provider, query the database, or persist text captured from the visible UI.

The native `Tooltip` opened by a quest marker belongs to the same runtime
experience but not to the `MapText` domain. Its geographic context remains
map-owned, while its displayed quest title is resolved from the canonical
`Quest` sheet and the committed `QuestPlate` cache.

This flow replaces the current viewport-shaped `StringArrayData` identity for
map surfaces. Panning, zooming, node recreation, and partial repaint must not
create new canonical rows or translation requests.

## Invariants

- The canonical original text always comes from the active client-language
  game sheets.
- `AreaMap`, `_NaviMap`, `Teleport`, `TelepotTown`, and `_AreaText` consume the
  same persisted entity and cache for geographic text.
- Native quest-marker Tooltips consume `QuestPlate.TranslatedQuestName`; quest
  titles are never copied into `MapText` or translated through `TooltipText`.
- The database remains the source of truth for completed translations.
- Cache publication occurs only after a successful database commit.
- Prefetch uses the existing bounded persistence coordinator and queued
  translation broker.
- No second provider queue, persistence queue, or map-only translation
  pipeline is introduced.
- Native UI callbacks only resolve a stable map context and apply committed
  cache values.
- The full `Teleport` window applies matching PlaceNames through its local
  setup or refresh `AtkValue` buffer. It must not scan every global string
  array or the complete 502-node addon tree on steady-state frames.
- An unmatched or ambiguous visible value remains game-owned and unchanged.
- Overlay-only mode never mutates native nodes, `AtkValue` values, or
  `StringArrayData` slots.
- Native and swap modes restore only exact plugin-owned mutations.
- Generation, cancellation, and shutdown gates prevent stale cache
  publication.

## Architecture diagrams

The rendered diagrams provide a quick operational view. Each diagram links to
its editable Mermaid source.

### End-to-end architecture

![Map sheet-first architecture](diagrams/map-sheet-first-architecture.svg)

[Mermaid architecture source](diagrams/map-sheet-first-architecture.mmd).

The relation sheets build a stable catalog. `PlaceName` and `Weather` provide
the canonical original fields. Translation and persistence run through the
existing bounded infrastructure. All map consumers read the same committed
cache.

### Background prefetch and persistence

![Map text prefetch sequence](diagrams/map-prefetch-sequence.svg)

[Edit the Mermaid prefetch source](diagrams/map-prefetch-sequence.mmd).

This sequence makes the DB-first rule explicit. A provider call happens only
after cache and database lookup miss. Cache publication happens only after the
database confirms the commit.

### Cache-only runtime application

![Map runtime application sequence](diagrams/map-runtime-apply-sequence.svg)

[Edit the Mermaid runtime source](diagrams/map-runtime-apply-sequence.mmd).

This sequence is the callback contract. `AreaMap` resolves the browsed map.
MiniMap resolves the current territory map. `Teleport` resolves stable
Aetheryte RowIds from `AgentTeleport.AetheryteList`. `TelepotTown` resolves the
stable Aetheryte, map, territory, and PlaceName identities in
`AgentTelepotTown`.
`_AreaText` resolves the player's current map and territory, then treats its
visible node text as presentation input only. A native quest-marker `Tooltip`
separates its visual level prefix, confirms the title against the active
client-language `Quest` sheet, and reads `TranslatedQuestName` through the
shared cache-first `QuestPlate` reader.
None of these callbacks can access the database or a provider.

### Canonical identity

![MapText canonical identity](diagrams/map-text-identity.svg)

[Edit the Mermaid identity source](diagrams/map-text-identity.mmd).

The identity includes the source sheet family. Visible UI state never enters
the source hash or persistent key.

## Ownership map

| Stage | Owner | Allowed work | Forbidden work |
| --- | --- | --- | --- |
| Sheet collection | `ReferenceTextPrefetchRuntime` and `MapSheetCatalog` builder | Read typed sheets and collect stable IDs | Read visible addon text as canonical source |
| Translation | Shared queued translation broker | Translate captured sheet fields | Translate inside an addon callback |
| Persistence | Shared persistence coordinator | DB-first lookup, promotion, and transactional upsert | Synchronous DB access from Framework or UI callbacks |
| Cache publication | `ReferenceTextCacheRegistry.MapTexts` | Publish detached rows after commit | Publish speculative or uncommitted translations |
| Full-map context | `AreaMap` consumer | Resolve `AgentMap.SelectedMapId` | Assume the current territory is the browsed map |
| MiniMap context | `_NaviMap` consumer | Resolve `CurrentMapId` or `ClientState.MapId` | Follow `SelectedMapId` from the full map |
| Teleport Window context | `Teleport` consumer | Resolve `AgentTeleport.AetheryteList` to stable `Aetheryte` RowIds and related PlaceName identities | Treat visible destination or area text as canonical identity |
| TeleportTown context | `TelepotTown` consumer | Resolve `AgentTelepotTownData.Entries` plus current-map fallback | Limit a cross-map Aethernet list to only the current map |
| Area Toast context | `_AreaText` consumer | Resolve current map and territory and match one unambiguous cached `PlaceName` | Persist or translate the visible toast text |
| Quest marker Tooltip | `TooltipHandler` plus `QuestLuminaResolver` | Preserve the level prefix and apply committed `QuestPlate.TranslatedQuestName` | Store quest titles in `MapText` or fall through to generic `TooltipText` translation |
| Presentation | Shared map presentation resolver | Apply complete, unique cached pairs | Persist, translate, or guess unmatched live text |
| Shutdown | Existing generation and coordinator owners | Cancel work, drain accepted writes, and block stale publication | Let disposed generations repopulate caches |

For diagnosis, database checks, and the in-game gate, use the
[map sheet-first runbook](map-sheet-first-runbook.md).

## Configuration ownership

The `Maps` category inside `Whats, Whens and Hows` is the canonical owner for
every MapText-backed consumer:

- `TranslateAreaMap` controls both `AreaMap` and `_NaviMap` and exposes their
  shared display mode.
- `TranslateAethernetWindow` controls `TelepotTown` and exposes its independent
  display mode under the user-facing name `Aethernet Window`.
- `TranslateTeleportWindow` controls `Teleport` and exposes its independent
  display mode under the user-facing name `Teleport Window`.
- `TranslateAreaToast` controls `_AreaText`, including its display mode and
  overlay styling. The existing `TranslateToast` master toggle remains a
  required parent gate.

These settings are not duplicated in the Quest Windows or Toast category
selectors. Runtime wiring and persistence ownership do not change when a
setting moves in the configuration UI.

## Canonical sheet graph

Only sheets with translatable source fields produce `MapText` rows. Relation
sheets build the catalog used to scope and resolve those rows.

### Translatable sources

- `PlaceName`
  - `Name`
  - `NameNoArticle`
  - `NamePrepositional`
    - used only when the original game client language is German
    - the current Dalamud-shipped Lumina type exposes this third string column
      as `PlaceName.Unknown0`; the column order and German semantics are
      verified against the `PlaceName` sheet schema
- `Weather`
  - `Name`
  - `Description`

Schema cross-check: <https://github.com/xivapi/ffxiv-datamining/blob/master/csv/de/PlaceName.csv>

### Relation and context sources

- `Map`
  - `PlaceNameRegion`
  - `PlaceName`
  - `PlaceNameSub`
  - `TerritoryType`
- `TerritoryType`
  - `PlaceNameRegion`
  - `PlaceNameZone`
  - `PlaceName`
  - `Map`
  - `Aetheryte`
  - `WeatherRate`
- `MapMarker`
  - `PlaceNameSubtext`
  - `DataType` and `DataKey`
  - `DataType` 1 or 2 resolves `Map`
  - `DataType` 3 resolves `Aetheryte`
  - `DataType` 4 resolves `PlaceName`
- `MapSymbol`
  - `PlaceName`
- `Aetheryte`
  - `PlaceName`
  - `AethernetName`
  - `Territory`
  - `Map`
- `WeatherRate`
  - up to eight `Weather` references and their rates

`MapCondition`, `MapExclusive`, `MapMarkerRegion`, `MapReplace`, and `MapType`
may constrain availability or layout, but do not define canonical translated
text in the first implementation.

## Persisted entity

Add one map-domain entity and table:

```text
MapText
  Id
  SourceKind                 PlaceName or Weather
  ReferenceId               source sheet RowId
  OriginalName
  OriginalDescription
  OriginalNamePrepositional
  OriginalLang
  TranslatedName
  TranslatedDescription
  TranslatedNamePrepositional
  TranslationLang
  TranslationEngine
  GameVersion
  SourceContentHash
  CanonicalPayloadAsText
  CreatedDate
  UpdatedDate
  RowVersion
```

The canonical identity is:

```text
SourceKind + ReferenceId + OriginalLang + TranslationLang
  + TranslationEngine policy + GameVersion + SourceContentHash
```

`SourceKind` is required because `PlaceName` and `Weather` RowIds occupy
independent namespaces. It uses explicit stable numeric values and is included
in every database, cache, coordinator, and in-flight identity.

`MapText` is one row per translatable sheet value, not one row per viewport and
not one duplicated payload per `Map.RowId`. The map-to-text relationship is
rebuilt from the installed game sheets and held in a read-only catalog. This
keeps the database normalized and allows `AreaMap`, `_NaviMap`, `Teleport`,
`TelepotTown`, and `_AreaText` to reuse the same committed translation.

For `PlaceName`, the generic secondary description fields carry the canonical
`NameNoArticle` source and translation when it differs from `Name`. For
`Weather`, those fields retain their normal `Description` meaning. Dedicated
nullable fields carry `NamePrepositional` for `PlaceName` only when the
original game client language is German. Other source languages persist those
fields as `NULL`. The typed `SourceKind` keeps both payload shapes explicit
without adding a second table.

Existing `stringarraydatas` map rows remain historical compatible data. The
migration does not rewrite or delete them. Map callbacks stop consulting them
after the sheet-first consumer is enabled.

## Canonical payload

`MapTextCanonicalPayload` has a stable JSON shape containing:

- schema version
- source kind
- reference RowId
- canonical name
- canonical description, when present
- canonical prepositional name, when the source language is German
- translated name and description, when complete
- translated prepositional name, when the source language is German

The source hash includes only the source kind, RowId, and canonical original
fields. It never includes visible node addresses, viewport contents, selected
markers, native array ordinals, or translated output.

## Prefetch and persistence

The existing reference-text runtime owns bounded sheet prefetch. It gains map
registrations that:

1. walk the relation sheets to collect stable `PlaceName` and `Weather` IDs
2. materialize canonical payloads from `PlaceName` and `Weather`
3. load exact and reusable rows through the shared persistence coordinator
4. translate missing fields through the shared queued translation broker
5. persist through the shared reference-text writer using the same coordinator
6. publish detached `MapText` rows only after commit

Background batches use the existing per-tick admission budget. Visible map
consumers may request higher-priority prefetch for known missing identities,
but the callback itself only records the requested IDs in bounded in-memory
state. Provider and database work still starts outside the addon callback.

Prior-version promotion is allowed only when the source kind, RowId, original
language, and source-content hash match. A game-version change alone does not
force retranslation of unchanged sheet text.

## Read-only map catalog

`MapSheetCatalog` is rebuilt for the active client language and game version.
It contains:

- `Map.RowId` to `TerritoryType.RowId`
- `Map.RowId` to related `MapTextIdentity` values
- `TerritoryType.RowId` to related `MapTextIdentity` values
- `Aetheryte.RowId` to its direct, map, and territory PlaceName identities
- marker `DataType` and `DataKey` resolution rules
- canonical normalized text to one or more typed identities

The catalog stores identities and canonical sheet text only. It does not store
translations, provider state, database rows, or native pointers.

The cache joins catalog identities to committed `MapText` rows for the current
translation scope. A visible string may be applied only when:

- it matches a canonical original form for the active map context, or
- it matches a committed translated form for that same identity, and
- all matching identities resolve to the same original and translated pair

Ambiguous matches are left unchanged.

## Consumer context

### `AreaMap`

Use `AgentMap.SelectedMapId` as the primary map identity because the user can
browse a map other than the current territory. Fall back to a proven map row
from the current addon payload or `ClientState.MapId` only when the selected ID
is unavailable.

### `_NaviMap` and MiniMap

Use `AgentMap.CurrentMapId` or `ClientState.MapId`. MiniMap must not follow
`SelectedMapId` while a different full map is open.

Both consumers resolve the same `MapTextIdentity` values and read the same
cache. They differ only in context selection, native value discovery, and
presentation ownership.

### `Teleport` Window

The full world destination list is the runtime addon `Teleport`, separate from
the town Aethernet addon `TelepotTown`. The consumer reads the stable
`AetheryteId` values from `AgentTeleport.AetheryteList`. `MapSheetCatalog`
joins each ID to its `Aetheryte`, `Map`, `TerritoryType`, and `PlaceName`
relations before live text is considered.

The visible destination and area columns are presentation input only. Fee
values, gil totals, ticket counts, and empty-state or column labels never enter
the canonical identity. Probe evidence identifies the fixed labels `Area`,
`Aetheryte`, `Fee`, and `There are no aetherytes to display.` as `Addon` sheet
rows 8510, 8511, 8512, and 8507. Those rows are outside `MapText` and remain
game-owned until a dedicated sheet-backed `Addon` text flow owns them.

`Teleport` is a dense, continuously refreshed addon. Its native presentation
path compares only string-compatible `AtkValue` entries from `PreSetup` and
`PreRefresh` against the already-built `MapTextPresentationLookup`. Exact
PlaceName matches are replaced in that local payload before the game renders
the rows. The Aetheryte identity scope is reused while the agent-list address,
destination count, map context, and catalog remain unchanged.

Native-only steady-state `PreDraw` performs no node traversal. A node pass is
scheduled only for a changed payload that needs hover presentation or for a
new committed map-cache revision that was not consumed by a setup or refresh
payload. The Teleport consumer also skips global `StringArrayData` discovery;
the subscribed Teleport array observed by the probe contains balances rather
than geographic text.

Estate destinations can expose a geographic PlaceName plus a dynamic estate
label. The geographic value can resolve through `MapText`; the dynamic estate
label remains unchanged when no canonical PlaceName identity matches it.

### Native `Tooltip` from quest markers

Hovering a quest marker on `AreaMap` or MiniMap opens the shared native
`Tooltip` addon. A value such as `Lv. 15 Keyward Bound` contains two different
ownership domains:

- `Lv. 15` is game-owned presentation and remains unchanged.
- `Keyward Bound` is a canonical quest title from the active client-language
  `Quest` sheet.

`TooltipHandler` tests candidate suffixes against `QuestLuminaResolver`. Once
the title resolves to a stable Quest RowId, it builds a managed `QuestPlate`
probe and uses the existing runtime cache and bounded persistence coordinator.
The first miss admits one asynchronous interactive read. A successful,
current-generation cache publication requests one fresh pre-draw resolution;
there is no frame-by-frame polling.

When `TranslatedQuestName` is ready, the handler rebuilds the visible value
with the original level prefix. While the read is pending or when no committed
translation exists, the native text stays game-owned. A confirmed quest marker
must not consult the generic `TooltipText` store, call a provider, or persist a
duplicate tooltip translation.

### `TelepotTown` and TeleportTown

FFXIVClientStructs exposes the town Aethernet addon and agent with the game's
historical `TelepotTown` spelling. The user-facing surface is TeleportTown.

The consumer reads `AgentTelepotTownData.Entries` and scopes lookup with each
entry's stable `AetheryteId`, `MapId`, `TerritoryTypeId`, `PlaceNameId`, and
`PlaceNameId2`. The entry map and territory contexts are unioned because one
town Aethernet list can span more than the player's current map. Direct
PlaceName identities keep destination labels sheet-owned even when a native
list entry crosses that boundary.

If the agent data is temporarily unavailable, the consumer falls back to the
current map and territory context. It never falls back to visible list text as
canonical input.

### `_AreaText` Area Toast

The Area Toast remains identifiable through the `_AreaText` addon lifecycle.
Its visible node text is matched only against the current map and territory
identity set. `MapTextPresentationLookup` accepts a complete, unambiguous cache
pair and rejects missing, incomplete, or ambiguous names.

The generic `IToastGui.Toast` callback does not expose the native toast subtype.
When Area Toast translation is enabled, normal toast routing therefore remains
addon-owned so `_AreaText` can use `MapText` without accidentally treating
`_WideText` or `_TextClassChange` as map text. Existing historical
`ToastMessage` rows are preserved but are no longer read or written by
`_AreaText`.

## Presentation

At each relevant lifecycle pass:

1. resolve the consumer map context
2. compare map identity, translation scope, and map-cache revision with the
   last applied state
3. index the current readable native text values
4. resolve exact catalog-backed translation pairs
5. apply native, overlay, or swap presentation
6. retain exact mutation ownership for guarded restoration

No missing value triggers provider or database work in this path. A cache
revision change schedules a bounded reapply without frame-by-frame retries.

## Mappy reference patterns

The following Mappy patterns inform context resolution, but Mappy is not a
canonical translation source:

- `AgentMap.SelectedMapId` for the browsed full map
- `AgentMap.CurrentMapId` for current-territory-only markers
- `AgentMap.OpenMapByMapId` for stable map identity
- `MapMarker` `DataType` and `DataKey` resolution
- `Map`, `MapMarker`, and `Aetheryte` sheet joins used by its map selector

Reference: <https://github.com/harbingerftw/Mappy>

## Migration and rollout

1. Add `MapText`, its additive migration, canonical payload, cache, and
   persistence tests.
2. Add sheet ID collection and canonical payload tests for every relation
   family above.
3. Add bounded prefetch and post-commit publication using the shared runtime.
4. Convert `AreaMap` to cache-only `MapText` application.
5. Convert `_NaviMap` to the same cache-only application.
6. Convert `Teleport` to the same cache-only application using stable
   `AgentTeleport.AetheryteList` identities.
7. Convert `TelepotTown` to the same cache-only application using stable agent
   entry identities.
8. Convert `_AreaText` to the same cache-only application using current map and
   territory identities while preserving its native, overlay, and swap modes.
9. Route native quest-marker `Tooltip` titles through the cache-first
   `QuestPlate` reader without changing geographic `MapText` ownership.
10. Disable live map translation and persistence through `StringArrayDatas`.
11. Validate migration compatibility, build, unit tests, Mock/DalaMock startup,
   the synchronous database audit, and repeated in-game map transitions.

The in-game gate must verify repeated open and close cycles, selected-map
changes, panning, zooming, adjacent-area transitions, aetheryte labels, marker
subtext, region and subarea labels, MiniMap weather, and TeleportTown destination
lists across multi-map Aethernet networks. The full Teleport Window must apply
area, destination, and region PlaceNames while leaving fees, balances, tickets,
and `Addon` sheet labels unchanged. Quest-marker Tooltips must preserve their
level prefix, use the matching `QuestPlate` title, remain compact for a single
line, and never create generic Tooltip translations. Provider logs must show no
calls originating from any map addon callback.

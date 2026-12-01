# Action-adjacent reference text sheet flow

This flow owns reusable action-adjacent sheet text that can be reused by
`ActionMenu` and future surfaces without depending on the live addon payload as
the source of truth.

## Active families

- `GeneralActionText`
- `BuddyActionText`
- `CompanyActionText`
- `CraftActionText`
- `PetActionText`
- `EventActionText`
- `EventItemText`
- `BgcArmyActionText`
- `AozActionText`
- `PvPActionText`
- `MountActionText`
- `EurekaMagiaActionText`
- `MainCommandText`
- `MainCommandCategoryText`
- `DeepDungeonItemText`

## Code paths

- runtime tick:
  [PluginRuntimeUi.cs](/C:/Dante/_dalamud/Echoglossian/PluginUI/PluginRuntimeUi.cs)
- prefetch runtime:
  [ReferenceTextPrefetchRuntime.cs](/C:/Dante/_dalamud/Echoglossian/NativeUI/Helpers/ReferenceTextPrefetchRuntime.cs)
- canonical payload:
  [ReferenceTextCanonicalPayload.cs](/C:/Dante/_dalamud/Echoglossian/NativeUI/Helpers/ReferenceTextCanonicalPayload.cs)
- persistence:
  [ReferenceTextPersistenceHelper.cs](/C:/Dante/_dalamud/Echoglossian/DBHelpers/ReferenceTextPersistenceHelper.cs)
  [ReferenceTextDbOperations.cs](/C:/Dante/_dalamud/Echoglossian/DBHelpers/ReferenceTextDbOperations.cs)
- cache registry:
  [ReferenceTextCacheRegistry.cs](/C:/Dante/_dalamud/Echoglossian/Cache/ReferenceTextCacheRegistry.cs)
  [ReferenceTextCacheStore.cs](/C:/Dante/_dalamud/Echoglossian/Cache/ReferenceTextCacheStore.cs)

## Data flow

```text
Excel sheet rows
  -> ReferenceTextPrefetchRuntime
  -> ReferenceTextCanonicalPayload
  -> specific row factory per family
  -> specific DB table
  -> specific ReferenceText cache
  -> aggregated cache registry lookups
  -> consumers such as ActionMenu, ActionDetail, and ItemDetail
```

## `MainCommand` and `MainCommandCategory` placement

- `MainCommand` belongs to this sheet-backed canonical flow as `MainCommandText`.
- `MainCommandCategory` belongs to this flow as `MainCommandCategoryText`.
- The live `_MainCommand` addon now resolves its seven category payload slots
  by stable `MainCommandCategory.RowId`; the addon remains responsible only for
  capture, geometry, presentation, and restoration.
- `AddonContextMenuTitle` and `SystemMenu` keep their dynamic `GameWindow`
  fallback until they expose a stable command identity.
- `EventItem` and `DeepDungeonItem` also live in dedicated sheet-backed tables.
- `ActionDetail` and `ItemDetail` may now consume this flow by stable
  identity (`id + lang + engine + gameVersion`) when the dedicated
  `ActionTooltip` / `ItemTooltip` tables are not the right source of truth.

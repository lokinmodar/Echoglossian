# List of usable Excel Sheets that contain actions information

The action-adjacent sheets are not routed into one generic entity. The current
target storage is split by sheet family so capture, translation, persistence,
and cache lookups stay specific while the prefetch mechanics remain reusable.

- `Action + ActionTransient` -> `ActionTooltip` table + `ActionTooltipCacheManager`
- `AozAction + AozActionTransient` -> `AozActionText` table + specific reference-text cache
- `PetAction` -> `PetActionText` table + specific reference-text cache
- `CraftAction` -> `CraftActionText` table + specific reference-text cache
- `BgcArmyAction + BgcArmyActionTransient` -> `BgcArmyActionText` table + specific reference-text cache
- `CompanyAction` -> `CompanyActionText` table + specific reference-text cache
- `GeneralAction` -> `GeneralActionText` table + specific reference-text cache
- `BuddyAction` -> `BuddyActionText` table + specific reference-text cache
- `EventAction` -> `EventActionText` table + specific reference-text cache
- `EventItem` -> `EventItemText` table + specific reference-text cache
- `MountAction` -> `MountActionText` table + specific reference-text cache
- `EurekaMagiaAction` -> `EurekaMagiaActionText` table + specific reference-text cache
- `PvPAction` -> `PvPActionText` table + specific reference-text cache
- `MainCommand` -> `MainCommandText` table + specific reference-text cache
- `MainCommandCategory` -> `MainCommandCategoryText` table + specific
  reference-text cache
- `DeepDungeonItem` -> `DeepDungeonItemText` table + specific reference-text cache

`MainCommand` and `MainCommandCategory` have different canonical roles:

- `MainCommand.RowId` owns command names and descriptions.
- `MainCommand.MainCommandCategory.RowId` owns command grouping.
- `MainCommandCategory.RowId` owns the seven `_MainCommand` category labels.
- The live `_MainCommand` addon owns category index capture, button bounds,
  presentation, and restoration only.

Canonical category payloads resolve from `MainCommandCategoryText` by RowId and
do not create redundant `GameWindow` rows. The live fallback remains limited
to payload identities that cannot be reconciled to those category RowIds.


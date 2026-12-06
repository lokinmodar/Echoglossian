# Issue #258 DB-8 validation

## Scope

- The production entrypoint implements `IAsyncDalamudPlugin`. Configuration,
  database migration, startup cache projections and textures load before the
  framework callbacks are registered. Native setup and restoration run through
  the framework dispatcher. Migration failure aborts startup before handlers
  begin consuming the database.
- The awaited startup SQLite work uses one short-lived startup context with the
  previous connection defaults. It runs outside framework callbacks. Existing
  coordinated preloads that retry in the background retain their readiness
  gates for provider work.
- Disposal stops new persistence admission, restores and unregisters the native
  UI during ordinary plugin unload, and joins the coordinator, configuration
  flush and active translation broker. The coordinator keeps its existing
  five-second drain window before requesting cancellation. Framework shutdown
  skips restoration of native nodes when the game is tearing down its UI.
- Plugin unload closes both translation and persistence admission before
  dispatching native restoration. The host wait is limited to six seconds,
  including the five-second persistence drain window and a one-second grace
  period. If cleanup is still pending, the retiring instance keeps the
  process-wide lifetime gate until native cleanup, owned broker drains and
  the final configuration save settle. A new load waits at this gate with
  Dalamud's load cancellation token. This protects reloads across assembly
  load contexts without discarding a final configuration write.
- The DB editor uses the shared coordinator for detached page reads and
  committed edits and deletes. An edit only writes the scalar fields changed by
  the user. The editor presents terminal results on its owning UI thread.
- The API cleanup uses typed addon lookups and scoped ImGui groups, tabs and
  editor controls. Broker shutdown closes admission under its lock,
  then cancels and joins the worker before disposing its signaling resources.

The database schema, migration history, lookup identities and persistence
format remain compatible.

## Audit

The same audit script and categories report 63 findings, down from 89.
DB-2 moves from 10 to 8, DB-4 from 42 to 34, DB-7 from 22 to 18 and DB-8
from 13 to 1. DB-3 remains at 2. The remaining DB-8 entry is the intentional
startup context described above. The residual classifier findings remain
visible in `docs/issue-258-sync-db-hotpath-inventory.md` for DB-9.

## Verification

The Debug solution and all three test projects built with zero errors.
The original DB-8 runs passed 1,886 unit tests, 42 DalaMock tests and 145
Previewer tests. The shutdown follow-up passed 44 DalaMock tests, including
the two new lifecycle regressions. The EF model matches the last migration.

| Contract | Evidence |
| --- | --- |
| Hosted load initializes registrations and seeds the capability cache | `StartPluginAsync_marks_expected_startup_stages` and `StartPluginAsync_initializes_the_llm_capability_cache` |
| Unload waits for persistence and settings | `DisposeAsync_AwaitsAcceptedWrite` and `DisposeAsync_FlushesLastConfigurationSnapshot` |
| Both admissions close before an owned addon unload callback | `DisposeAsync_ClosesTranslationAndPersistenceBeforeAddonRestore` |
| Host timeout leaves reload fenced while the final save is blocked | `DisposeAsync_DeadlineKeepsReloadExcludedUntilBlockedSettingsFlushCompletes` |
| Editor reads detached pages and persists edits or deletes | `Hosted_DbEditor_ReadsAndWritesDetachedRows` and `DbEditorWindow_OpenAndSelectTable_UsesHostNotificationAdapter` |
| Broker cancels outside the admission lock and joins its work | `DisposeAsync_RejectsAdmissionWhileCancellationCallbackIsRunning` and `Dispose_CancelsActiveAndQueuedTerminalSubscribers` |

For the broker regression, a targeted counterfactual restored synchronous
cancellation under the admission lock. The same xUnit filter executed one
test and exited 1 because shutdown returned only after the callback stopped.
The restored source was rebuilt and the same test exited 0. This paired
check covers the broker lock, while the other rows report passing behavioral
tests on the implementation.

The hosted tests exercise the production load and dispose methods, including
a write held open during unload, the final settings flush, and the DB editor
read/edit/delete round trip. The standalone preview tests exercise the shared
editor with an isolated preview database. DalaMock supplies an inline
dispatcher for headless lifecycle tests. It cannot verify the game's thread
affinity, native addon restoration or frame timing.

In game, use the exact Debug DLL recorded on the pull request:

1. Load with an existing database, then start the game with the plugin enabled.
   Confirm configuration, fonts, overlays and translations load.
2. Open the configuration and switch among the four tabs. Hover over an action
   and an item, then check an overlay backed by an addon.
3. In the DB editor, switch tables and pages, then edit and delete a disposable
   test row. Confirm completion reloads the current page and that the saved
   values survive plugin reload.
4. Change a setting, then reload or unload promptly while translation work is
   pending. Verify the setting persisted, native text was restored on ordinary
   unload and the plugin loads again without hanging.
5. Close the game with the plugin enabled and inspect the plugin log for
   unexpected migration or shutdown failures.

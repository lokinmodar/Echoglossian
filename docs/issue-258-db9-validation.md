# Issue #258 DB-9 validation

## Baseline and disposition

The DB-8 merge `78647a16bf6132542e0cd905c845d3e570d3da7b` reproduced 63
findings with the original audit. The stage labels are routing hints based on
paths. The table maps every finding to the caller and owner inspected at that
revision. The [generated inventory](issue-258-sync-db-hotpath-inventory.md)
lists the 29 reviewed observations in the final source.

| Original findings | Count | Caller and owner | Disposition |
| --- | ---: | --- | --- |
| DB-2 ReferenceText wrappers and helper | 8 | Two calls from the unused `Echoglossian.FindReferenceText` / `InsertReferenceText` wrappers. Two context constructions, two query terminals and two saves in `ReferenceTextPersistenceHelper` supported those wrappers and unit fixtures. | Removed the obsolete API. Runtime prefetch and on-demand work already use the reference cache and `ReferenceTextPersistenceWriter`. Fixtures now use the canonical async merges and finders. |
| DB-3 QuestPlate probe | 2 | Debug command `/egloquestprobe` called `LogQuestProbe` and then used a directly constructed context plus `ToList` in `LogQuestPlateRows`. | Live game state is read in the command callback. A bounded interactive coordinator read materializes detached QuestPlate rows on its reader worker and logs them after the live snapshot. The id-or-name predicate and language, engine, game version and row id sort order are preserved. Repeated identical in-flight probes can share one diagnostic result. |
| DB-4 action, item and trait wrappers / helpers | 24 | Six helper calls from `ActionItemTooltipDbOperations` and six findings each in the action, item and trait helpers: two context constructions, two queries and two saves. The plugin-level wrappers had only fixture callers. | Removed the parallel sync APIs. The existing caches and coordinator writer still own runtime fallback, historical promotion and post-commit publication. Fixtures exercise the async merges and coordinator-backed engine reuse. |
| DB-4 `AsyncSerialActionPump` | 4 | The idle signal in `Flush` serves the file-log and diagnostic test flush methods. `Shutdown` waits for idle and joins the worker in file-log teardown and prefetch-owner cleanup. `ProcessQueue` waits for its signal on the dedicated worker. | File operations and worker coordination remain visible. The Framework accepted-quest tick enqueues managed work. The pump passes DB work to the coordinator and attaches a continuation to its task, so joining the pump does not wait for a SQLite result. |
| DB-4 `TooltipHandler` | 4 | `TranslateAndPersistGameWindowPayloadAsync` reads `task.Result` in a continuation after checking `RanToCompletion`. | Already-completed translation result reads. The persistence task is returned by the continuation and unwrapped. |
| DB-4 structured tooltip overlay | 2 | `HasPublishedStructuredTooltipOverlayContent` checks whether clearing needs a diagnostic. `DrawStructuredTooltipOverlay` reads published display and text state. | These waits protect in-memory overlay state. Their critical sections have no DB operation. |
| DB-7 EF design-time factory | 1 | EF tools call `IDesignTimeDbContextFactory.CreateDbContext`. | The factory constructs options and a context for migration tooling. It is distinct from the pooled runtime factory. |
| DB-7 translator debugger | 1 | `TranslatorMetricsWindow.Draw` calls `ResolveCompletedRetranslationTask` after a user-triggered visible-dialogue request. | The Draw consumer reads the result only after the completion, fault and cancellation checks. The request uses async persistence. |
| DB-7 provider wrappers | 16 | `ITranslator.Translate` implementations for Amazon, ChatGPT, Claude, DeepL (two branches), DeepSeek, Gemini, Google V2, GTranslate, LibreTranslate, LmStudio, Microsoft, Ollama, OpenRouter, Yandex Public and Yandex. | These waits belong to the synchronous network provider API. The call from synchronous `TranslationService` has no Framework, addon lifecycle, Draw, PreDraw or startup consumer in the plugin. The broker and runtime handlers invoke async translation. |
| DB-8 startup context | 1 | `LoadAsync` awaits `PrepareDatabaseAsync` before installing runtime callback registrations. | Context construction is reported as a startup observation. The startup context retains the migration connection defaults and awaits migration and cache projections with the load token. |

**Comparison.** The original 63 findings consist of 32 legacy findings, two
findings for one active Debug database query, 22 non-database waits, five
completed task result reads, one design-time construction and one startup
construction. The final enforced audit reports zero prohibited findings and 29
reviewed observations. Two further candidates exposed by recognizing
coordinator callback parameters are recognized by operation: the capability
writer enumerates EF's in-memory `DbSet.Local` view, and reference-text snapshot
membership predicates execute as part of an asynchronously materialized query.

## Runtime boundaries checked

- Framework tick in `PluginRuntimeUi` reaches accepted-quest, reference-text
  and action/item prefetch. The visible surfaces and the registered addon
  lifecycle and PreDraw handlers read their existing shared caches and use
  nonblocking admission or the translation broker on a miss. The audit scans
  their helpers and persistence adapters as well as their callback files.
- Draw calls the shared overlay renderer, structured tooltip presentation, DB
  editor and translator debugger. Editor work crosses the coordinator through
  detached reads and async edit/delete requests. The UI polls terminal results.
- Startup, normal unload, shutdown and reload retain the DB-8 lifetime fences,
  cancellation, five-second persistence drain and six-second host wait. The
  Debug probe adds no independent queue, context, cache or shutdown owner.
- The installed Dalamud 15.0.4.2 SDK and official `CommandInfo`,
  `ICommandManager`, `IFramework` and `IAsyncDalamudPlugin` references
  were checked. The synchronous command delegate captures game state and
  admits work. Its background read and publication use managed values only.

The audit reuses the existing Windows PR workflow. In `-Enforce` mode a
prohibited finding fails even when it appears in the comparison baseline.
Reviewed observations identify specific call forms and files, and the baseline
still detects changed or additional observations. This is a source-pattern
audit with explicit caller review. SQLite provider APIs can execute I/O
synchronously internally, so runtime placement on coordinator workers remains
part of the persistence contract.

## Automated verification

The executable changes were checked at
`0a395d2a727ca3979dcae84f32ae17b28b06df01` on Windows x64 with .NET SDK
10.0.400, Dalamud 15.0.4.2 and EF 10.0.10. The final PR head adds this
verification record and has its own Debug build.

| Check | Evidence |
| --- | --- |
| Solution and suites | Debug solution and test projects built. 1,888 unit tests, 44 Mock/DalaMock tests and 145 Previewer tests passed. |
| Query regression gate | `AuditScript_EnforceRejectsBaselineSyncQueryInsideCoordinatorCallback` passed with an async query and rejected `Task.FromResult(query.ToList())` after adding the regression to an isolated baseline. `AuditScript_StartupContextIsReviewedButNeighboringSyncQueryFails` confirmed the startup observation remains visible and a synchronous query in the same block fails. |
| Production-path counterfactual | Temporarily replaced the probe's `ToListAsync(token)` with `Task.FromResult` around `ToList()`. The CI command rejected `sync-ef-query` at the expected probe call. Restoring the file passed with zero prohibited findings and 29 reviewed observations. |
| Existing database and policy | EF `migrations has-pending-model-changes` found no differences. `Migrate_FromPenultimateBaseMigration_ThroughPooledRuntimeFactory_PreservesDataAndHistory` drove an existing SQLite database forward with its data and migration history. `LiveTooltipFallback_CompatiblePolicyReusesDifferentEngineRows` and `LiveReferenceTextFallback_CompatiblePolicyReusesDifferentEngineRow` exercised real coordinator reads from isolated SQLite fixtures. |
| Hosted plugin and DB editor | `StartPluginAsync_marks_expected_startup_stages`, `Hosted_DbEditor_ReadsAndWritesDetachedRows`, `DisposeAsync_AwaitsAcceptedWrite`, `DisposeAsync_FlushesLastConfigurationSnapshot` and `DisposeAsync_DeadlineKeepsReloadExcludedUntilBlockedSettingsFlushCompletes` covered startup, detached editor reads/writes and owned shutdown. |
| Standalone preview | `DbEditorWindow_OpenAndSelectTable_UsesHostNotificationAdapter` exercised the shared editor with the isolated preview backend. |

The DalaMock dispatcher is inline. The hosted suite verifies lifecycle and DB
editor wiring and cannot validate the real game's framework thread affinity,
the live quest probe, native addon restoration or duty frame times.

## Manual in-game evidence

The user validated the DB-8 DLL at `1885baa`. Its logs captured unloads of
1.03 s and 14 ms without a persistence error. They contain no comparable
frame-time series. The original issue observed approximately 110 to 87 FPS,
two-second prefetch bursts and one-second WAL writes. These measurements supply
the scenario and cadence to look for.

1. Verify the DB-9 DLL hash and load it in Dalamud with your existing database.
   Back up the config and database with the plugin stopped. Confirm that
   settings and stored translations load. Open MainCommand, action/item/trait
   tooltips and ToDoList or Journal. Open the DB editor, switch tables and pages
   and edit/delete only a disposable test row. Run `/egloquestprobe <id>` for
   an accepted quest and check the live snapshot and sorted QuestPlate block.
2. In duty, keep the same character, route or scene, target language, translator
   and settings throughout. Enable global translation, MainCommand and
   tooltips, plus at least one accepted-quest surface. Keep at least five
   accepted quests. Use the same FPS cap and capture tool across runs. Capture
   at least 10 uninterrupted minutes after warmup. Repeat from equivalent
   warm database copies for comparisons. Use separate disposable copies for a
   cold-target-row comparison.
3. Export the raw frame times from PresentMon or an equivalent recorder.
   Record median, p95 and p99 in milliseconds and the FPS range. Save
   timestamped `Echoglossian.log` and `accepted-quest-prefetch-activity.log`
   excerpts. Capture timestamped `WriteFile` events for
   `Echoglossian.db-wal` with a filtered filesystem trace and compare their
   intervals to prefetch bursts and frame-time spikes. Record busy/retries,
   queue depths and age, batch/write counts and unchanged suppressions where
   visible. Internal coordinator counters without a corresponding capture
   should be recorded as unavailable.
4. Separately from the timed run, change a setting while translation activity
   is pending. Unload/reload promptly, check native restoration and settings,
   and confirm the DB editor edit persists. Record unload/reload duration and
   any persistence or shutdown diagnostics. Keep the raw timestamps to assess
   recurring correlations.

## In-game comparison and publication

The maintainer approved DB-9 after in-game testing. [PR #310](https://github.com/lokinmodar/Echoglossian/pull/310)
records two 10-minute CapFrameX captures at 3840×2160. The reference build
was Debug `4.2601.0829.2219+fcda77e8c294a9a821c18b23db12cc9828138d38`,
and the DB-9 build was from `5c23501d688eac887754645363ce4644117c1b2b`.

| Metric | Pre-#258 | DB-9 |
| --- | ---: | ---: |
| Median frame time | 11.82 ms | 11.50 ms |
| p95 frame time | 14.05 ms | 13.69 ms |
| p99 frame time | 21.72 ms | 15.15 ms |
| Frames above 33.3 ms | 452 | 9 |
| Frames above 33.3 ms after the first minute | 267 | 1 |

The pre-#258 spikes after the first minute had a median interval of 2.006 s.
The DB-9 capture had an 11.24-second gap in the first minute. The final row
compares the following nine minutes of both captures, when the recurring
two-second pattern was absent on DB-9. WAL write timing was not measured.

DB-9 is live in [`v4.2601.1207.2331`](https://github.com/lokinmodar/Echoglossian/releases/tag/v4.2601.1207.2331)
through [D17 #9663](https://github.com/goatcorp/DalamudPluginsD17/pull/9663).

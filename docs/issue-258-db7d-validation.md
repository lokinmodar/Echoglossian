# Issue #258 DB-7D validation

DB-7D moves residual runtime persistence away from addon callbacks and keeps SQLite authoritative. It reuses the process-wide `PersistenceCoordinator`, the QuestPlate runtime cache, the dialogue writer, the Tooltip cache and the translation broker.

## Runtime paths

- Journal, JournalDetail, JournalAccept, JournalResult, ScenarioTree and RecommendList use cache-first QuestPlate lookups. Bounded readers preserve quest-id, message and name fallback order, language and engine matching, hash compatibility and cross-version reuse. Name-only probes have their own lookup identity. Version promotion and canonical merges use the shared writer.
- JournalAccept and JournalResult await an authoritative read before submitting missing text to the provider. Dedicated popup rows retain their independent keys and merge policy. The broker publishes fresh results after the writer completes. The legacy AreaMap handler uses the same async title path, while current map registration continues to use the StringArrayData handler.
- ToDo awaits its dedicated lookup in the existing visible operation and uses a committed row before invoking a provider. A completed write can publish only to the operation that still owns the visible payload.
- Tooltip reads use the existing cache. If startup preload fails, a coordinated read repairs that projection while new Tooltip provider work waits for the projection. A committed write or a cache clear invalidates older recovery snapshots. Dedicated writes publish detached rows after commit under the existing owner guard.
- TextGimmickHint resolves the stored row or checks an ambiguous original pointer using managed data. It rejects late presentation after reset and publishes new translations after commit. Optional quest and hint clipboard writes run through the Framework after a successful commit.
- Accepted quest, normal quest surfaces and nameplate prefetch use the async provider entry point. Font download retries now await network transfers and delays on their existing worker. Glossary tests use the existing asynchronous refresh contract.

## Audit

The unmodified audit script confirmed 119 total findings at the DB-7C base and 89 at DB-7D. DB-7 fell from 52 to 22. The baseline refresh removed 30 occurrences and added none.

| Category | DB-7C base | DB-7D |
| --- | ---: | ---: |
| Blocking wait | 35 | 33 |
| Direct context | 33 | 17 |
| Persistence helper call | 8 | 8 |
| Synchronous bulk write | 1 | 0 |
| Synchronous migration | 1 | 1 |
| Synchronous EF query | 26 | 19 |
| Synchronous EF save | 15 | 11 |
| Total | 119 | 89 |

The DB-7C baseline attributed 32 occurrences to `DbOperations`, 19 to waits and 1 to a factory. Of the 32 database occurrences, 28 were removed. This includes runtime queries and writes, direct context construction and the generic lookup/insert path with no production caller. The 4 startup occurrences in `CreateOrUseDb` still run from plugin construction before coordinator startup. Startup migration is part of DB-8.

The 19 waits comprised 16 synchronous provider bridges, 1 completed-task read in `TranslatorMetricsWindow`, 1 glossary-file wrapper called only by tests and 1 font download on a worker. The glossary and font waits were removed. The 16 provider findings belong to the public `TranslationService.Translate` and `ITranslator.Translate` compatibility route, including the two DeepL bridges. Production prefetch and addon translation now call `TranslateAsync`. The sync service route checks preload readiness in memory and the provider bridges perform provider work. The metrics extraction runs after completion, with fault and cancellation handled before it reads the result.

`EchoglossianDbContextFactory.CreateDbContext` implements the synchronous EF design-time contract. Plugin startup wires `EchoglossianDbContextRuntimeFactory` into the coordinator, which requests its own contexts through `CreateDbContextAsync`.

DB-2 remains at 10, DB-3 at 2, DB-4 at 42 and DB-8 at 13. These include pre-existing compatibility helpers, startup preloads, the explicit quest-probe diagnostic command, completed-task observations and the DB editor. See the [generated audit inventory](issue-258-sync-db-hotpath-inventory.md) for the full list.

## Automated validation

- Debug solution, unit test project and Mock test project built with zero errors.
- Unit tests: 1,885 passed. Targeted cases cover SQLite lookup and writes, canonical fallback and invalidation by committed changes, Tooltip recovery and guarded publication, ToDo row reuse and captured provider identity.
- Mock/DalaMock: 39 passed. The hosted ToDo regression drives a real lookup miss, writer commit, lookup hit and rejection after disposal through the production plugin instance and its database. The hosted suite also exercises existing startup, handler registration and shutdown contracts.
- `dotnet ef migrations has-pending-model-changes`: no pending model changes.
- The checked-in audit passed with 89 findings and 22 in DB-7.

The hosted ToDo test covers managed payload persistence. Live quest and tooltip addon nodes, TextGimmickHint pointer recovery, frame pacing and external provider timing still require in-game verification.

## Follow-up from in-game testing

The Journal list could discard a tracked original title during refresh when the native node still displayed its own translation. This was present before DB-7D. The list now keeps the original while it owns the matching native text and discards the snapshot when the row changes. JournalDetail restoration passed the initial in-game check.

A follow-up in-game test confirmed restoration and exposed a swap reactivation problem. Journal now observes rows after the game finishes updating them. When the logical rows are unchanged and the game restores an owned title, the handler reapplies the cached native text directly.

The focused suite covers Journal post-update registration and five ownership and reapplication cases. A separate review regression holds a reader in the coordinator, queues a quest lookup, and commits a different quest before letting the queued lookup run. The resulting projection is published using the revision captured by the executing query.

For the Journal retest, open the list in swap mode and enable translation while the window stays open. Verify that the list shows translated titles and the hover shows the source. Scroll or select another quest to trigger a refresh. Disable translation and confirm the source titles return, then enable it again and confirm the translation returns. Repeat with the global toggle and the Journal-specific toggle.

## In-game verification

1. Load the Debug DLL from the PR head with a populated translation database. Enable quest, dedicated ToDo, Tooltip and TextGimmickHint translation with the usual engine and target.
2. Open Journal and JournalDetail, accept a quest, complete one, and open RecommendList or ScenarioTree. Exercise a saved quest and an uncached quest. Verify title and body reuse, the original text while a lookup is pending, and the translated result when ready. Repeat in native, overlay and swap modes where supported.
3. Open ToDo, hover a Tooltip including a quest marker, and trigger a gimmick hint. Change the visible payload while a provider request is pending. Verify that the newer payload keeps ownership and that pending text never overwrites another addon or leaves a native mutation behind on reload.
4. Reload the plugin. Reopen the same surfaces and confirm DB reuse. If clipboard copying is enabled, confirm it fires for a saved result. Inspect `Echoglossian.log` for SQLite lock errors, repeated lookups after a cache hit or shutdown exceptions.
5. In an instance with the original #258 settings, capture at least ten minutes of frametime and log activity. Compare with the previous Debug DLL, especially the recurring two-second pulse and visible request latency while prefetch is active.

The PR and issue stay open through this human validation gate.

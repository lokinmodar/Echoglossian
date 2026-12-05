# Issue #258 DB-7C Validation

## Scope

DB-7C removes synchronous database access from the runtime paths that own LLM
capability rules, provider observations and persistent translation failures.
It deliberately leaves the residual `DbOperations` helpers and synchronous
translator compatibility wrappers for DB-7D.

The migrated flow reuses the process-wide `PersistenceCoordinator`:

- capability rules and provider observations share one coordinated writer;
- persistent translation failures use a coordinated writer with the existing
  exact request identity;
- startup projections are loaded asynchronously and provider work waits for
  committed DB-first state;
- the synchronous compatibility translation entry point never blocks for a
  preload and returns the original text while the projection is unavailable;
- model refresh promotion awaits coordinated persistence instead of opening a
  separate context;
- caches receive detached snapshots only after the coordinator commits;
- capability preload waiters survive live resets and resume when a current
  committed projection is available, or cancel with the caller or writer;
- the capability projection rejects reads superseded by a reset or write;
  committed rules and observations update the current cache in writer order;
- accepted writes drain independently of later caller cancellation;
- unregister disables publication and cancels preload retries before the
  shared coordinator stops accepting new work.

No table, migration, save format or lookup identity changes in this stage.

The configuration follow-up keeps the MapText-backed controls under one owner
while moving the Maps category inside `Whats, Whens and Hows`. Area Map and
Mini Map continue to share one toggle, and the Aethernet Window and Area Toast
controls retain their existing runtime semantics.

`CutSceneSelectString` is no longer a separate navigation category. Its toggle,
display mode and overlay styling now live inside Selection Dialogs beside the
regular SelectString controls, without changing persisted settings.

## Behavior and regression coverage

SQLite-backed regressions cover:

- asynchronous startup preload of capability rules, observations and stable
  translation failures;
- DB-first waiting in asynchronous provider paths and nonblocking behavior in
  the synchronous compatibility path;
- post-commit publication and no publication after a failed commit;
- exact seven-field capability observation identity, with the provider error
  code remaining mutable;
- overlapping observation and rule batches without duplicate rows;
- two same-identity translation failures admitted across consecutive
  transactions, preserving failure count, first origin and latest origin;
- live configuration refresh rehydrating a new capability cache generation;
- a pending model refresh surviving a cache reset, and a pending preload wait
  cancelling on writer retirement;
- rules and observations committing after the replacement preload finishes,
  and a read started before a commit being rejected when it publishes later;
- accepted rule, observation and failure writes draining after retirement or
  caller cancellation without late cache publication;
- source and target language, engine, provider, endpoint, model and policy
  identity remaining unchanged;
- model refresh promotion for OpenAI-compatible, DeepSeek, Claude, Gemini,
  OpenRouter, Ollama and LM Studio paths.

## Audit attribution

The synchronous database baseline changes from 134 to 119 findings. DB-7
changes from 67 to 52. No findings were added.

The 15 removed findings are:

- 3 from `Cache/LlmCapabilityCacheManager.cs`;
- 2 from `Cache/TranslationFailureCacheManager.cs`;
- 4 from the removed `DBHelpers/LlmCapabilityPersistenceHelper.cs`;
- 4 from the removed `DBHelpers/TranslationFailurePersistenceHelper.cs`;
- 1 helper call from `LlmCapabilityPolicyService`;
- 1 helper call from `LlmCapabilityRefreshPromoter`.

Other stage counts remain unchanged: DB-2 has 10, DB-3 has 2, DB-4 has 42
and DB-8 has 13 findings.

The 52 remaining DB-7 findings are reserved for DB-7D: 32 are residual
`DbOperations` paths, 19 are blocking compatibility waits in translators or
diagnostic UI, and 1 is the design-time/runtime context factory. The translator
wrappers are blocking provider compatibility paths, not synchronous database
access reintroduced by DB-7C.

## Automated proof

- `dotnet build Echoglossian.sln -c Debug --no-restore`: passed with 0 errors.
- `dotnet build Echoglossian.Tests\Echoglossian.Tests.csproj -c Debug --no-restore`:
  passed with 0 errors.
- `dotnet test Echoglossian.Tests\Echoglossian.Tests.csproj -c Debug --no-build
  -p:VSTestMaxCpuCount=1`: 1,868 passed.
- Focused capability and failure writer regressions: 15 passed.
- `dotnet build Echoglossian.Mock.Tests\Echoglossian.Mock.Tests.csproj -c Debug
  --no-restore`: passed with 0 errors after restoring the project assets file
  absent from the clean worktree.
- `dotnet test Echoglossian.Mock.Tests\Echoglossian.Mock.Tests.csproj -c Debug
  --no-build -p:VSTestMaxCpuCount=1`: 37 passed.
- `dotnet ef migrations has-pending-model-changes --context
  Echoglossian.EFCoreSqlite.EchoglossianDbContext`: no pending model changes.
- `scripts\audit-sync-db-hotpaths.ps1`: passed with 119 findings and 52
  remaining DB-7 findings.
- `MapsConfigTabContractTests`: 2 passed, proving that Maps is no longer a
  top-level tab and remains the single owner of all MapText consumer settings.
- Hosted Previewer capture of the configuration window: passed; the top-level
  Maps tab is absent after rebuilding the Previewer against the updated plugin.

The hosted Mock suite proves plugin startup, seeded capability preload and
shutdown wiring. DalaMock does not invoke external translation providers or
drive live model discovery responses, so provider-specific refresh and
failure-learning behavior still requires in-game validation.

## Required human validation

Use the exact Debug DLL recorded in the PR delivery.

1. Reload the plugin with existing translated content and capability or
   failure rows in the database. Confirm the first translation request does
   not bypass committed DB-first state and the game thread remains responsive.
2. Translate normal text through the configured engine after startup. Confirm
   successful translations still apply and no repeated capability or failure
   database activity appears for already known state.
3. For an LLM engine with model discovery enabled, refresh the model list.
   Confirm the discovered models remain visible and the refresh does not stall
   the configuration window or framework thread.
4. If a provider reports an unsupported structured parameter, confirm the
   observation and promoted exact-model rule persist, then confirm a later
   request follows the learned capability policy after plugin reload.
5. Exercise a stable Google V2 no-translation result if that provider variant
   is available. Confirm the exact request is suppressed after the committed
   failure is published and remains suppressed after reload.
6. Change target language or translation engine while the plugin is active,
   preferably during a live model refresh, then translate and refresh the
   model list again. Confirm capability preload completes and the refresh no
   longer reports itself in flight. If the provider reported an unsupported
   parameter during the change, confirm the next request applies the saved
   rule without a plugin reload.
7. Unload or reload while a model refresh, capability observation or stable
   failure write is pending. Confirm there is no shutdown exception, late
   cache publication or corrupted database row.
8. Inspect `Echoglossian.log` for persistence rejection loops, repeated preload
   attempts after success, SQLite errors or provider calls that repeat only
   because the committed projection was unavailable.
9. Open `Whats, Whens and Hows`, select the Maps category and confirm that Area
   Map plus Mini Map, Aethernet Window and Area Toast controls are present.
10. Select Selection Dialogs and confirm that regular SelectString and
    CutSceneSelectString settings are both present, while CutSceneSelectString
    no longer appears as a separate category.

Stop after testing this exact Debug artifact. No merge, tag, release or
`DalamudPluginsD17` change is authorized by this validation document. Issue
#258 remains open for DB-7D and DB-8.

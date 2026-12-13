# Issue 258 DB-6 validation

Worktree: `C:\Dante\_dalamud\Echoglossian\.worktrees\issue-258-07-string-array-data`.

Branch: `issue-258-07-string-array-data`, targeting `v4-series`.

## Implementation

- The shared persistence coordinator now owns `StringArrayData` startup preload, cache-miss reads, writes, batching, commit, rollback and shutdown drain. No schema or translation-provider pipeline was added.
- The process-lifetime writer snapshots caller-owned rows and publishes detached values only after a successful commit. Cache generation guards reject preload, read and write callbacks from a retired session.
- The shared cache serializes worker publication, exposes stable candidate snapshots and preserves a newer committed value when a slower startup projection finishes later.
- Structured GameWindow and map-surface handlers perform cache-only reads on addon callbacks. A cache miss schedules an asynchronous database lookup before translation, so persisted translations remain reusable without blocking the callback thread or calling the provider again.
- Map-surface completion no longer uses `ContinueWith` or `.Result`. Existing native, overlay and swap presentation ownership remains unchanged.
- Identical values generate no SQL UPDATE or timestamp change. Accepted writes drain during shutdown without republishing into a retired cache.

## Audit attribution

The synchronous database baseline changes from 206 to 189 findings. DB-6 changes from 17 to zero. The removed findings cover three direct contexts, four synchronous queries, two synchronous saves, two blocking task reads and six synchronous persistence-helper calls across the cache, helper, structured GameWindow and map-surface paths.

Other stage counts remain unchanged: DB-2 has 10, DB-3 has 2, DB-4 has 42, DB-7 has 122 and DB-8 has 13 findings.

## Automated proof

- `scripts\audit-sync-db-hotpaths.ps1`: passed, 189 findings, zero DB-6 findings.
- `dotnet build Echoglossian.sln -c Debug --no-restore`: passed.
- `dotnet build Echoglossian.Tests\Echoglossian.Tests.csproj -c Debug --no-restore`: passed.
- `dotnet test Echoglossian.Tests\Echoglossian.Tests.csproj -c Debug --no-build`: 1,762 passed.
- `dotnet build Echoglossian.Mock.Tests\Echoglossian.Mock.Tests.csproj -c Debug --no-restore`: passed.
- `dotnet test Echoglossian.Mock.Tests\Echoglossian.Mock.Tests.csproj -c Debug --no-build -p:VSTestMaxCpuCount=1`: 34 passed.

SQLite tests exercise actual preload, cache-miss read, commit, rollback, no-op SQL suppression, snapshot isolation, generation rejection and accepted-write drain. Hosted Mock validation proves production writer ownership and retirement. It does not drive real game `StringArrayData`, addon lifecycle payload capture or native UI application.

## Required human validation

Use the Debug DLL from `bin\x64\Debug\win-x64\Echoglossian.dll`. The PR delivery records its exact source commit, file version and SHA-256.

1. Open structured GameWindow surfaces such as Character/Profile and `_MainCommand`, plus AreaMap or another map surface with existing persisted translations. Confirm reuse without a new provider request.
2. Visit a previously unseen structured payload, wait for translation, close and reopen the surface, then reload the plugin. Confirm the committed translation is reused and no repeated translation loop appears.
3. Exercise overlay-only, native and swap modes, including the global translation toggle. Confirm native restoration, original-text overlay behavior and no stale text after source, target, engine or addon-content changes.
4. Repeatedly open, close and switch among Character, main-command and map surfaces during database activity. Confirm there is no visible save-related stutter or frame drop and no recurring errors in `Echoglossian.log`.
5. Unload or reload while a new structured translation is being saved. Confirm the accepted write can finish, while no completion from the retired session changes the newly loaded UI or cache.

Native payload capture, application, layout and frame-time behavior require this in-game check. Stop after producing the tested Debug artifact. No merge or release publication is authorized before the user validates that exact DLL and expressly requests the next action.

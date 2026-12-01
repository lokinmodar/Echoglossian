# Issue 258 DB-7B validation

Worktree: `C:\Dante\_dalamud\Echoglossian\.worktrees\issue-258-db7b-async-persistence`.

Branch: `issue-258-db7b-async-persistence`, targeting `v4-series`.

## Implementation

- The shared bounded persistence coordinator now owns startup reads and writes for ToastMessage, NamePlateMessage and ContextMenuText. No schema, save-format or provider pipeline was added.
- Addon, ToastGui, NamePlateGui and ContextMenu callbacks use committed in-memory projections only. Provider work remains gated until the corresponding startup projection is available, preserving DB-first lookup without querying EF or SQLite from the callback thread.
- The UI-surface writer snapshots caller-owned rows, uses stable dedupe identities and publishes detached values only after a successful commit. Generation and shutdown guards prevent late preload or write completion from repopulating a retired cache.
- Toast and nameplate insert-only semantics remain unchanged. ContextMenu keeps its historical update behavior while equivalent translated content now produces an unchanged persistence result without an unnecessary SQL update.
- Toast, nameplate and ContextMenu persistence no longer uses `Task.Run` wrappers around database work. The existing translation services, bounded persistence lanes and shared caches remain the only runtime pipelines.
- Toast and quest-toast overlay viewport synchronization no longer blocks the framework or UI thread on `SemaphoreSlim.Wait`. Overlay content and display state use the existing immutable or volatile snapshots, so a concurrent publisher cannot stall a draw callback.
- Overlay-only, native and swap ownership remains unchanged. The migration changes persistence and synchronization placement, not which surface mutates native text.

## Audit attribution

The synchronous database baseline changes from 154 to 134 findings. DB-7 changes from 87 to 67. The 20 removed findings are 8 direct database-context constructions, 5 synchronous EF queries, 3 synchronous EF saves and 4 blocking overlay semaphore waits.

The removed database findings were owned by `Cache/NamePlateCacheManager.cs` and the toast, nameplate and ContextMenu paths in `DBHelpers/DbOperations.cs`. The blocking waits were owned by `NativeUI/AddonHandlers/Toasts/ToastGuiSupportedToastRuntime.cs` and `UIOverlays/TranslationOverlay/TranslationOverlayDrawer.cs`.

Other stage counts remain unchanged: DB-2 has 10, DB-3 has 2, DB-4 has 42 and DB-8 has 13 findings. DB-7 remains open for DB-7C and DB-7D.

## Automated proof

- `dotnet build Echoglossian.sln -c Debug --no-restore`: passed with 0 errors.
- `dotnet test Echoglossian.Tests\Echoglossian.Tests.csproj -c Debug --no-build`: 1,845 passed.
- Focused legacy retrieval engine-selection regression: 11 passed after the test lifetime was updated to preload and retire the shared toast cache explicitly.
- `dotnet build Echoglossian.Mock.Tests\Echoglossian.Mock.Tests.csproj -c Debug --no-restore`: passed with 0 errors after restoring the previously absent project assets file.
- `dotnet test Echoglossian.Mock.Tests\Echoglossian.Mock.Tests.csproj -c Debug --no-build -p:VSTestMaxCpuCount=1`: 37 passed. The first full run had one 30 ms debouncer timing failure outside the changed code; the isolated test and the complete serial rerun both passed.
- `scripts\audit-sync-db-hotpaths.ps1`: passed with 134 findings and 67 remaining DB-7 findings.

SQLite-backed tests exercise startup preload, cache-first lookup, post-commit publication, unchanged upserts, source and engine selection, caller snapshots, cancellation, generation rejection and shutdown publication guards. Contract tests cover cache gates in ToastGui, addon-toast and ContextMenu runtime paths plus nonblocking overlay drawing.

The hosted Mock suite proves production startup and shutdown wiring, but DalaMock does not drive real ToastGui, NamePlateGui, ContextMenu addon payload capture, native node mutation or overlay presentation. Those behaviors still require in-game verification.

## Required human validation

Use the Debug DLL from `bin\x64\Debug\win-x64\Echoglossian.dll`. The PR delivery records its exact source commit, file version and SHA-256.

1. Trigger normal, error, quest, class-change and wide-text toasts that already have persisted translations. Confirm immediate reuse without a new provider request.
2. Trigger previously unseen toast text, wait for translation, then repeat it and reload the plugin. Confirm the committed translation is reused without a repeated translation loop.
3. Visit translated player, battle NPC, event NPC and event-object nameplates. Confirm existing rows are reused and unseen names persist, survive reload and do not cause periodic framework-thread stalls.
4. Open ContextMenu with existing and unseen rows. Confirm committed translations win before provider work, unseen rows translate once, and subsequent opens and reloads reuse the persisted row.
5. Exercise overlay-only, native and swap modes for every applicable toast and ContextMenu surface. Confirm overlay-only does not mutate native text, native mode applies translated text, and swap mode keeps original text in the overlay.
6. Rapidly replace, hide and finalize toast and ContextMenu surfaces while translation or persistence is pending. Confirm stale completions do not replace newly visible content or repopulate a retired session.
7. Unload or reload while a new toast, nameplate or ContextMenu translation is being saved. Confirm accepted work can drain and no shutdown exception or late cache publication appears.
8. Monitor `Echoglossian.log`, SQLite errors and frame pacing while toast or quest-toast overlays are repeatedly shown. Confirm draw callbacks do not exhibit the previous semaphore-related FPS dip or hot-path log amplification.

Stop after testing this exact Debug artifact. No merge, tag, release or `DalamudPluginsD17` change is authorized by this validation document. Issue #258 remains open for DB-7C, DB-7D and the separately scoped MainCommand sheet-backed follow-up.

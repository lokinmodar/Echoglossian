# Issue 258 DB-7A validation

Worktree: `C:\Dante\_dalamud\Echoglossian\.worktrees\issue-258-db7a-async-persistence`.

Branch: `issue-258-db7a-async-persistence`, targeting `v4-series`.

## Implementation

- The shared bounded persistence coordinator now owns reads and writes for Talk, BattleTalk, TalkSubtitle, MiniTalk, CutSceneSelectString, generic selection dialogs and quest dialogue metadata. No schema, save-format or provider pipeline was added.
- Addon callbacks perform cache-only dialogue lookups. A cache miss schedules an asynchronous database read before translation, preserving DB-first reuse without blocking the framework or addon callback thread.
- Dialogue writes snapshot caller-owned rows and publish detached cache values only after a successful commit. Equivalent upserts preserve the existing no-op behavior without an unnecessary SQL update.
- Source request identifiers prevent stale asynchronous results from changing visible handler state. Writer generation and shutdown guards prevent late read or write completion from publishing into a retired session.
- CutSceneSelectString and generic selection-dialog persistence now carry cancellation through the shared writer and no longer wrap asynchronous database work in a separate `Task.Run` pipeline.
- Hidden translation overlays no longer synchronize native addon bounds or scan the loaded-addon list every frame. NamePlate retains an explicit hidden-sync opt-in because its synchronization step can publish a new distance-aware frame.
- MapText-backed consumer settings now live in one Maps category inside Whats, Whens and Hows: Area Map plus Mini Map, Aethernet Window and Area Toast.

## Audit attribution

The synchronous database baseline changes from 189 to 156 findings. DB-7 changes from 122 to 89. The 33 removed findings are 20 direct database-context constructions, 10 synchronous EF queries, 2 synchronous EF saves previously owned by `DBHelpers/DbOperations.cs` dialogue paths, and 1 blocking overlay semaphore wait previously executed by `PluginRuntimeUi` on every draw frame.

Other stage counts remain unchanged: DB-2 has 10, DB-3 has 2, DB-4 has 42 and DB-8 has 13 findings. DB-7 remains open for DB-7B through DB-7D.

## Automated proof

- `scripts\audit-sync-db-hotpaths.ps1`: passed, 156 findings and 89 remaining DB-7 findings.
- `dotnet build Echoglossian.sln -c Debug --no-restore`: passed.
- `dotnet test Echoglossian.Tests\Echoglossian.Tests.csproj -c Debug --no-build -p:VSTestMaxCpuCount=1`: 1,813 passed.
- `dotnet build Echoglossian.Mock.Tests\Echoglossian.Mock.Tests.csproj -c Debug --no-restore`: passed after restoring the previously absent project assets file.
- `dotnet test Echoglossian.Mock.Tests\Echoglossian.Mock.Tests.csproj -c Debug --no-build -p:VSTestMaxCpuCount=1`: 37 passed.

SQLite tests exercise database-backed reads, callback-cache publication, post-commit publication, no-op upserts, source and engine selection, caller snapshots, cancellation, generation rejection, metadata conflict handling and shutdown drain. The hosted Mock test proves production ownership and retirement of the dialogue writer. DalaMock does not drive real Talk-family or selection-dialog addon payload capture, native node mutation or overlay presentation, so those behaviors still require in-game verification.

## Required human validation

Use the Debug DLL from `bin\x64\Debug\win-x64\Echoglossian.dll`. The PR delivery records its exact source commit, file version and SHA-256.

1. Open Talk, BattleTalk, TalkSubtitle, MiniTalk, CutSceneSelectString and the generic SelectYesno, SelectOk, SelectString and SelectIconString dialogs with existing persisted translations. Confirm reuse without a new provider request.
2. Visit previously unseen dialogue and selection payloads, wait for translation, close and reopen each surface, then reload the plugin. Confirm the committed translation is reused without a repeated translation loop.
3. Exercise overlay-only, native and swap modes where available. Confirm overlay-only does not mutate native text, native mode applies translated text, and swap mode keeps original text in the overlay.
4. Rapidly change dialogue sources and hide or finalize selection dialogs while reads, translation or persistence are pending. Confirm stale completions do not replace the newly visible source or repopulate a hidden surface.
5. Unload or reload while a new dialogue translation is being saved. Confirm accepted work can drain while no retired-session completion changes the new session's cache or UI.
6. Monitor `Echoglossian.log` and frame pacing while repeatedly opening these surfaces. Confirm there is no recurring synchronous save-related stutter, database error or hot-path log amplification.
7. With no translated addon or configuration window open, compare the same scene with the plugin enabled and disabled. Confirm hidden overlays no longer cause a persistent FPS drop. Then open Talk, TalkSubtitle, CutSceneSelectString and each toast overlay once to confirm visible overlay anchoring still follows the native surface.

Stop after testing this exact Debug artifact. No merge, tag, release or `DalamudPluginsD17` change is authorized by this validation document.

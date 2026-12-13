# Issue 258 MainCommand sheet-first validation

## Scope

This focused gate is consolidated into DB-7B PR #305. It converts the
canonical `_MainCommand` category payload from live-text and `GameWindow`
ownership to the `MainCommandCategory` sheet while preserving the existing
`MainCommand` command table and shared reference-text persistence pipeline.

Base at implementation start:

- implementation branch: `issue-258-maincommand-sheet-flow`
- base: `origin/v4-series`
- base commit: `a2ac7b3bf248a8397fd3bb9d09a978b7b3a200e1`
- consolidated delivery branch: `issue-258-db7b-async-persistence`
- delivery PR: #305

## Instruction-source gap

The repository skill names these two instruction files, but neither exists in
the current base:

- `.github/instructions/reference-text-sheets.instructions.md`
- `.github/instructions/maincommand-reference-text.instructions.md`

The implementation therefore used the repository `AGENTS.md`,
`dalamud-reference-text-workflow`, the two MainCommand flow documents,
`ReferenceTextPrefetchRuntime`, `ReferenceTextCacheRegistry`,
`ReferenceTextPersistenceHelper`, and the actual runtime handlers as the
canonical local sources.

The stable `_MainCommand` mapping was cross-checked against the native menu
behavior documented by the FF14Accessibility project, where the category
button parameter is the `MainCommandCategory.RowId`:

- https://github.com/derbruedi/ff14-accessibility/blob/3207b2be68cebf49c14247aa2ac9b152c6468be9/FF14Accessibility/Services/MainCommandMenu.cs

## Preserved invariants

- `MainCommand` names and descriptions remain keyed by `MainCommand.RowId`.
- Categories use a dedicated additive `MainCommandCategoryText` entity keyed
  by `MainCommandCategory.RowId`.
- Command grouping remains the stored `MainCommandCategoryId` relationship.
- The signed sheet `SortID` is preserved in the new nullable `SortOrder`
  column without removing the existing `SortId` column.
- The existing reference-text broker, coordinator, writer, cache registry,
  generation guard, cancellation, and shutdown paths are reused.
- Cache publication occurs only after a successful database commit.
- Addon callbacks use cache-only lookup and never query EF or Lumina.
- Canonical category payloads do not create redundant `GameWindow` rows.
- Unexpected payload identities retain the existing live fallback.
- Native, overlay-only, swap, and owned-state restoration semantics remain in
  the shared GameWindow handler contract.

## Validation results

### Build

- `dotnet build Echoglossian.sln -c Debug --no-restore`: passed.
- `dotnet build Echoglossian.Tests\Echoglossian.Tests.csproj -c Debug --no-restore`: passed.
- `dotnet build Echoglossian.Mock.Tests\Echoglossian.Mock.Tests.csproj -c Debug --no-restore`: passed.
- Existing analyzer and Mock warnings remain; no new error was introduced.

### Automated tests

- focused MainCommand and reference-text tests: 66 passed, 0 failed.
- full consolidated `Echoglossian.Tests`: 1,861 passed, 0 failed.
- `Echoglossian.Mock.Tests`: 37 passed, 0 failed.

The focused regressions cover stable index-to-RowId mapping, category source
restoration, source/target/engine/version isolation, the three presentation
modes, signed command ordering metadata, shared coordinator persistence, and
post-commit cache publication.

### Persistence and migration

- migration: `AddMainCommandCategoryTexts`
- migration shape: additive table, additive lookup index, and nullable
  `maincommandtexts.SortOrder` column
- `dotnet ef migrations has-pending-model-changes`: no pending model changes

### Synchronous database audit

The MainCommand work introduces no audit delta. In the consolidated DB-7B
delivery, the audit remains at the DB-7B result:

- total findings: 154 before DB-7B, 134 after consolidation
- DB-7 findings: 87 before DB-7B, 67 after consolidation
- DB-2: 10
- DB-3: 2
- DB-4: 42
- DB-8: 13

The new handler and resolver introduce no database call in a callback.

### Mermaid documentation

Four Mermaid blocks in the two MainCommand flow documents passed the Mermaid
Studio syntax validator. They cover canonical persistence, RowId mapping,
addon-to-cache sequencing, and presentation/restoration state.

## Remaining in-game gate

DalaMock validates startup, migration, cache wiring, and shutdown. It does not
currently provide a real `MainCommand` or `MainCommandCategory` Lumina sheet,
nor a native `_MainCommand` refresh payload. The exact Debug DLL must therefore
be checked in game for:

1. progressive category translation after the shared prefetch commits rows;
2. stable category mapping across repeated opens and UI refreshes;
3. Native, Overlay, and Swap presentation;
4. restoration after disabling translation or changing scope;
5. no redundant `_MainCommand` `GameWindow` rows;
6. no callback-time database work or frame-time regression.

Issue #258 remains open after this gate for DB-7C and DB-7D. This consolidated
branch does not authorize merge, release, tag, or a DalamudPluginsD17 change.

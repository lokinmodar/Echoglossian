# MainCommand sheet flow

This document defines the canonical sheet-backed source for main-menu command
and category text. Live addons provide identity, geometry, lifecycle, and
presentation state. They are not the semantic source for sheet-covered rows.

## Canonical sources

| Sheet | Canonical text | Stable identity | Stored relationship |
|---|---|---|---|
| `MainCommand` | command `Name` and `Description` | `MainCommand.RowId` | `MainCommand.MainCommandCategory.RowId` |
| `MainCommandCategory` | category `Name` | `MainCommandCategory.RowId` | category RowId used by the native button |

`MainCommand.SortID` is signed. `MainCommandText.SortOrder` preserves that
signed value for deterministic command ordering. The older nullable `SortId`
column remains for compatibility with existing databases. `SortOrder` is
structural metadata and does not participate in the source-content hash, so
rows translated before this column existed remain reusable after upgrade.

## Persistence and cache ownership

- `maincommandtexts` stores canonical `MainCommand` rows.
- `maincommandcategorytexts` stores canonical `MainCommandCategory` rows.
- `ReferenceTextCacheRegistry` owns both in-memory stores.
- `ReferenceTextPrefetchRuntime` reads both sheets and admits missing work to
  the existing bounded translation broker.
- `ReferenceTextPersistenceWriter` and `PersistenceCoordinator` own database
  writes and post-commit publication.
- Cache rows are keyed by RowId, source language, target language, engine
  policy, game version, and source-content hash.

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {'primaryColor': '#4f46e5', 'primaryTextColor': '#ffffff', 'primaryBorderColor': '#3730a3', 'lineColor': '#94a3b8', 'secondaryColor': '#10b981', 'tertiaryColor': '#f59e0b', 'background': '#ffffff', 'mainBkg': '#f8fafc', 'nodeBorder': '#cbd5e1', 'clusterBkg': '#f1f5f9', 'clusterBorder': '#e2e8f0', 'titleColor': '#1e293b', 'edgeLabelBackground': '#ffffff', 'textColor': '#334155'}}}%%
flowchart LR
    MC[MainCommand sheet] --> MCP[MainCommand canonical payload]
    MCC[MainCommandCategory sheet] --> MCCP[Category canonical payload]
    MCP --> P[ReferenceTextPrefetchRuntime]
    MCCP --> P
    P --> B[Shared bounded translation broker]
    B --> W[ReferenceTextPersistenceWriter]
    W --> C[PersistenceCoordinator]
    C --> DB[(SQLite commit)]
    DB -->|success only| R[ReferenceTextCacheRegistry]
    DB -->|failure or cancellation| X[No cache publication]
```

## `_MainCommand` category identity

The native root menu exposes seven category labels in `AtkValue` positions 3
through 9. Those positions map directly to `MainCommandCategory.RowId` values
1 through 7. The mapping is independent of the visible text.

| `AtkValue` index | `MainCommandCategory.RowId` |
|---:|---:|
| 3 | 1 |
| 4 | 2 |
| 5 | 3 |
| 6 | 4 |
| 7 | 5 |
| 8 | 6 |
| 9 | 7 |

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {'primaryColor': '#4f46e5', 'primaryTextColor': '#ffffff', 'primaryBorderColor': '#3730a3', 'lineColor': '#94a3b8', 'secondaryColor': '#10b981', 'tertiaryColor': '#f59e0b', 'background': '#ffffff', 'mainBkg': '#f8fafc', 'nodeBorder': '#cbd5e1', 'clusterBkg': '#f1f5f9', 'clusterBorder': '#e2e8f0', 'titleColor': '#1e293b', 'edgeLabelBackground': '#ffffff', 'textColor': '#334155'}}}%%
flowchart TD
    A[Capture _MainCommand AtkValue index and button bounds]
    A --> B{Index 3 through 9?}
    B -->|yes| C[category RowId = index - 2]
    C --> D[Lookup MainCommandCategoryText by RowId and reuse scope]
    D --> E{Committed translation available?}
    E -->|yes| F[Apply through Native, Overlay, or Swap mode]
    E -->|no| G[Keep canonical original and wait for shared prefetch]
    B -->|no| H[Live GameWindow fallback for unreconciled payload only]
```

## Command grouping

Each `MainCommandText` keeps `MainCommandId`,
`MainCommandCategoryId`, `CategoryId`, `SortOrder`, icon metadata, and the
canonical source payload. Consumers that have a command RowId resolve the
command directly and group it by `MainCommandCategoryId`. They must not infer
identity from translated or visible labels.

The current `_MainCommand` root addon presents category buttons, so it consumes
`MainCommandCategoryText`. Adjacent command consumers continue to use
`MainCommandText` when they expose a stable command identity.

## Runtime invariants

1. Lumina access occurs in the shared prefetch runtime, not in addon callbacks.
2. Addon callbacks perform memory-cache lookup only.
3. Sheet-covered category payloads never create redundant `GameWindow` rows.
4. A live fallback is allowed only for a payload whose indices cannot be
   reconciled to the seven category RowIds.
5. Cache publication occurs only after a successful coordinator commit.
6. Source, target, engine policy, game version, generation, cancellation, and
   shutdown guards remain attached to the captured operation.
7. A cache revision change requests one handler refresh, so categories can
   appear progressively without polling the database or translating per frame.

## Code paths

- `NativeUI/Helpers/ReferenceTextPrefetchRuntime.cs`
- `Cache/ReferenceTextCacheRegistry.cs`
- `Cache/ReferenceTextCacheStore.cs`
- `DBHelpers/ReferenceTextPersistenceHelper.cs`
- `EFCoreSqlite/Models/MainCommandText.cs`
- `EFCoreSqlite/Models/MainCommandCategoryText.cs`
- `NativeUI/Helpers/MainCommandCanonicalTextResolver.cs`
- `NativeUI/AddonHandlers/MainMenu/MainCommandHandler.cs`

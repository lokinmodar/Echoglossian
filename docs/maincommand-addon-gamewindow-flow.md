# Main menu addon runtime flow

This document covers the live main-menu surfaces and their persistence
boundaries. `_MainCommand` is now sheet-first for its seven canonical category
buttons. Other dynamic surfaces retain their existing dedicated or live
fallback ownership until they expose a stable sheet identity.

## Runtime owners

| Surface | Handler | Semantic source | Live responsibility |
|---|---|---|---|
| `_MainCommand` | `MainCommandHandler.cs` | `MainCommandCategoryText` by RowId | capture index and bounds, apply, hover, restore |
| `AddonContextMenuTitle` | `AddonContextMenuTitleHandler.cs` | `MainCommandText` supplemental lookup, otherwise `GameWindow` | capture and present dynamic title text |
| `SystemMenu` | `SystemMenuHandler.cs` | `MainCommandText` supplemental lookup, otherwise `GameWindow` | capture and present filtered live payload |
| `ContextMenu` | `ContextMenuHandler.cs` | `ContextMenuText` | capture dynamic row-chain text and row bounds |

Shared live fallback base:

- `NativeUI/AddonHandlers/Common/DbFirstGameWindowAddonHandler.cs`

## `_MainCommand` sheet-first flow

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {'primaryColor': '#4f46e5', 'primaryTextColor': '#ffffff', 'primaryBorderColor': '#3730a3', 'lineColor': '#94a3b8', 'secondaryColor': '#10b981', 'tertiaryColor': '#f59e0b', 'background': '#ffffff', 'mainBkg': '#f8fafc', 'nodeBorder': '#cbd5e1', 'clusterBkg': '#f1f5f9', 'clusterBorder': '#e2e8f0', 'titleColor': '#1e293b', 'edgeLabelBackground': '#ffffff', 'textColor': '#334155'}}}%%
sequenceDiagram
    participant Game as _MainCommand addon
    participant Handler as MainCommandHandler
    participant Cache as MainCommandCategory cache
    participant UI as Native and hover presentation

    Game->>Handler: lifecycle payload with AtkValue indices 3..9
    Handler->>Handler: map index to category RowId
    Handler->>Cache: lookup RowId plus captured reuse scope
    alt committed translation exists
        Cache-->>Handler: canonical original and translation
        Handler->>UI: apply selected presentation mode
    else translation is pending
        Cache-->>Handler: canonical original or miss
        Handler->>UI: keep original, no live translation request
    end
    Cache-->>Handler: revision changes after commit
    Handler->>Handler: request one refresh
```

The handler consults the canonical category cache before any `GameWindow`
lookup. A payload made only of indices 3 through 9 is fully reconciled and is
never persisted to `GameWindow`. Unexpected payload indices may use the
existing live fallback path.

## Presentation modes

| Mode | Native addon | Hover overlay |
|---|---|---|
| Native | canonical translation | none |
| Overlay | canonical original remains untouched | canonical translation |
| Swap | canonical translation | canonical original |

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {'primaryColor': '#4f46e5', 'primaryTextColor': '#ffffff', 'primaryBorderColor': '#3730a3', 'lineColor': '#94a3b8', 'secondaryColor': '#10b981', 'tertiaryColor': '#f59e0b', 'background': '#ffffff', 'mainBkg': '#f8fafc', 'nodeBorder': '#cbd5e1', 'clusterBkg': '#f1f5f9', 'clusterBorder': '#e2e8f0', 'titleColor': '#1e293b', 'edgeLabelBackground': '#ffffff', 'textColor': '#334155'}}}%%
stateDiagram-v2
    [*] --> Original
    Original --> NativeTranslated: Native or Swap apply
    Original --> Original: Overlay mode
    NativeTranslated --> Original: disable, source transition, or Overlay mode
    NativeTranslated --> NativeTranslated: same scope and same generation
```

Restoration uses the same category RowId mapping. It does not reverse-match the
visible translated string. A source, target, engine, policy, version, or
generation transition invalidates prior native and hover state before a new
scope publishes.

## Other main-menu surfaces

### `AddonContextMenuTitle`

The title addon recycles one text node across submenu contexts and does not
currently expose the originating MainCommand RowId to this handler. Exact
canonical text reuse remains supplemental, and truly dynamic titles stay in
the live `GameWindow` fallback. Compatible-superset reuse remains disabled.

### `SystemMenu`

SystemMenu filters capture to its title and live entry nodes. It may reuse
`MainCommandText` as a supplemental canonical source, but dynamic rows without
a stable command identity remain in `GameWindow`. Compatible-superset reuse
remains disabled.

### `ContextMenu`

ContextMenu remains separate from `GameWindow`. It uses `ContextMenuText`
because instanced row labels cannot be reliably reconciled to MainCommand
sheets. Hover bounds come from each row, and decorated rows fall back to
tooltip presentation when native mutation is unsafe.

## Operation invariants

- Capture one `TranslationReuseScope` containing source language, target,
  effective engine, and engine-reuse policy.
- Retain that scope through lookup, translation, persistence, commit, and
  publication.
- Overlay-only mode does not mutate `AtkValue`s or text nodes.
- Native restoration runs only for state owned by the handler.
- Canonical cache updates request one refresh and never cause database work in
  the callback.
- Shared generation, cancellation, and shutdown guards reject stale work.

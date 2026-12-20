<!--
  Copyright (c) lokinmodar. All rights reserved.
  Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
-->

# Journal and JournalDetail Surface Fix Iteration Log

## Purpose

This log tracks regressions and fixes for the `Journal` and `JournalDetail` quest surfaces to avoid repeated regressions while native reflow work evolves.

## Mode Contract (must stay true)

`NativeUiTranslation`
- Apply translated text in native nodes.
- Do not register hover translation tooltips for this surface mode.

`TooltipTranslation`
- Keep native nodes untouched.
- Register hover tooltips with translated text.

`NativeUiTranslationWithOriginalTooltips`
- Apply translated text in native nodes.
- Register hover tooltips showing original source text.

## 2026-12-20 · Changing quests with JournalDetail open

The December 19 probe captured quest 69495 with two objectives and four
unused summaries from other quests. A hidden row can also belong to the
current quest and be outside the viewport. Match the populated rows against
the shared quest's TODO and SEQ entries before checking translation readiness.
Keep the capture in sibling order for repaint detection. Order the selected
rows by their local Y for layout and hover text.

The first objective shrank from 368 to 48 units as the game reused the row.
It even split the name `Julchiezain`. Use the row's available width when
auto-adjust has replaced the original width with a glyph measurement. Let the
game measure the translation, then suspend auto-adjust for the next assignment.
Retain the original SeString bytes, flags and dimensions for cleanup.

For quest 67011 the canvas grew to 1,157 units inside a 438-unit viewport.
The scrollbar still stopped at 655, leaving the last 64 units unreachable.
Rebind the same canvas and collision node 47 through `SetContentNode` when
the height changes. Preserve the scroll position within the new range and
leave the viewport fixed.

- `JournalDetail_ReusedCanvasIgnoresRetiredRows` alternates quests 69431 and
  69495 on the same controls. It checks the three summaries, both objectives,
  native width, hover contents, last paragraph and cleanup.
- `JournalDetail_ScrollRangeFollowsReflowAndRedraw` checks the 655 to 719
  change, the first unit of overflow, dragging, redraw and restoration.

These tests use simulated text metrics and scrollbar calls. In game, keep
the Journal open while alternating the two quests, scroll to the last line
with the wheel and the thumb, then disable translation while scrolled down.
Verify the last line clears the footer and the original text returns.

## 2026-12-16 · JournalDetail in [PR #320](https://github.com/lokinmodar/Echoglossian/pull/320)

The probe for quest 66974 at sequence 3 showed a 1,255-unit canvas inside a
438-unit viewport. Scrolling hid the description and objectives while the
summary was visible. Requiring all three sections in the viewport caused the
handler to select the completed-quest copy under hidden panel 44. Reading the
replacement title back as a new quest then lost the original on disable.

Read the title from node 38 and the active body from component 43. The
description is node 8, objective rows start at component 12 with text 3, and
summary rows start at component 52 with text 2. The ULD root is footer 53.
Use local row positions inside each section and keep the outer viewport fixed.
Only the completed panel uses node 46.

The shared quest projection supplies the current SEQ, matching TODO rows and
the earlier SEQ rows actually shown. Quest 66974 displays SEQ 01 and 02 as
history, TODO 02 as its objective and SEQ 03 as its description. The native
line breaks affect matching only. Preserve the original SeString bytes for
restoration.

The hosted tests in `NativeHudLayoutTests.JournalDetail.cs` load this quest
through Lumina and use synthetic native controls and text measurements.

- `JournalDetail_ScrolledQuestUsesSharedRowsInAllModes` checks the three display
  modes, hidden copy, optional history, completed panel and stable draws.
- `JournalDetail_DelayedRowsRestoreOnlyOwnedTextAndLayout` checks pending
  cache reads, prefetch, repaint, disable and unload.

In game, scroll from the description through the last summary, switch quests
and disable translation with the window open. Verify the rendered line spacing,
scroll range and hover bounds at the player's UI scale.

## Iteration 2026-05-31 (issue-181-journaldetail-reflow)

### Observed regressions

- `Journal` list entries could receive mismatched quest-name translations while scrolling.
- `JournalDetail` could apply only the quest title and skip body text because native application depended on one all-or-nothing readiness gate.
- Mode behavior drift was reported for the native+original-tooltip scenario.

### Root causes identified

- `Journal` reused live text nodes across rows while runtime cache still associated original text by node address.
- `JournalDetail` native write path required all sections to be ready at the same time, even when some translated sections were already available and safe to apply.

### Implemented fixes

- `Journal`: added node-reuse guard that resets per-node original/hover/native-mutation cache when visible node text no longer matches cached original or its cached translated counterpart.
- `JournalDetail`: removed all-or-nothing native gating and switched to section-diff based native apply:
  - name
  - description
  - objectives
  - summary
  Native mutation now occurs whenever at least one section differs from original; otherwise state is restored if previously mutated.

### Validation commands

- `dotnet build Echoglossian.sln -c Debug --no-restore`
- `dotnet test Echoglossian.Tests\\Echoglossian.Tests.csproj -c Debug --no-build`

### In-game validation checklist

- `Journal`:
  - Scroll long quest list up/down rapidly.
  - Confirm each row keeps correct translation mapping with no cross-row bleed.

- `JournalDetail` (`NativeUiTranslationWithOriginalTooltips`):
  - Confirm native title and body sections apply whenever their translated content is available.
  - Confirm hover displays original text for title/body hit regions.

- `JournalDetail` (`TooltipTranslation`):
  - Confirm native content stays original.
  - Confirm hover displays translated text.

- `JournalDetail` (`NativeUiTranslation`):
  - Confirm native content shows translated text.
  - Confirm no hover translation tooltip for this mode.

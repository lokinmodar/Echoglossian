# Issue 258 Async Persistence Baseline

## Evidence Status

Reference documents:

- Issue: https://github.com/lokinmodar/Echoglossian/issues/258
- [Master design](superpowers/specs/2026-09-01-issue-258-async-persistence-and-translation-toggle-design.md)
- [Current synchronous DB inventory](issue-258-sync-db-hotpath-inventory.md)

The Issue 258 report observed repeated drops from approximately 110 FPS to
87 FPS, accepted-quest prefetch bursts approximately every two seconds, and
SQLite WAL write activity approximately every second. These are reporter
observations, not a controlled benchmark.

## Controlled Scenario

1. Use the same Debug build, character, territory, target language, and
   translator for the before/after pair.
2. Enable global translation plus `TranslateActionMenuWindow`,
   `TranslateMainCommandWindow`, or `TranslateTooltips` so reference-text
   prefetch runs.
3. Enable at least one of `TranslateJournal`, `TranslateJournalDetail`,
   `TranslateToDoList`, `TranslateScenarioTree`, `TranslateRecommendList`, or
   `TranslateAreaMap` so accepted-quest prefetch runs.
4. Start with at least five accepted quests and a warm game session, then
   observe for two uninterrupted minutes without changing configuration.
5. Repeat once with a warm translation database and once with the targeted
   rows removed from a disposable database copy.

## Required Capture

- median, p95, and p99 frame time;
- observed FPS range;
- SQLite WAL write frequency and busy/retry count;
- persistence queue maximum depth and oldest-item age when those counters
  become available in DB-1;
- batch count, written-row count, and unchanged-row suppression count;
- timestamped excerpts from `Echoglossian.log` and
  `accepted-quest-prefetch-activity.log`.

## Comparison Rule

DB-2 and every later performance release append one dated before/after result
using this exact scenario. A result is not comparable if configuration,
translator, character quest set, observation duration, or database warmth
changes between the two captures.

## Logging Rule

Use summarized counters and lifecycle boundaries. Do not add per-frame or
per-row production logs to obtain the measurements.

## DB-2 Functional Validation - 2026-09-06/07 BRT

This session validated behavior but was not a controlled before/after
performance capture under the comparison rule above.

- Build SHA-256:
  `AE86FFC9FA436611C2492287D108027C03D02001EE1373DF767E187808A84349`.
- Translator observed in the session log: Google Translator.
- `Echoglossian.log` records accepted-quest and ReferenceText-adjacent activity
  through `2026-09-06T23:33:50-03:00`, followed by plugin-owned cache teardown
  beginning at `2026-09-06T23:33:54-03:00`.
- `Echoglossian.db-wal` was last written at `2026-09-06 23:33:50-03:00`, showing
  that the unload test occurred immediately after active persistence traffic.
- The first Test 5 attempt before owner-lifetime ReferenceText cancellation
  froze indefinitely on immediate re-enable. After the correction, the user
  repeated Test 5 and reported no unload/reload errors.

The following required comparison values were not emitted by the available
logs and therefore remain pending: median/p95/p99 frame time, comparable FPS
range, queue maximum depth and oldest-item age, batch and written-row counts,
unchanged-row suppression count, SQLite busy/retry count, and comparable WAL
write frequency. No performance claim is made from this functional session.

## DB-2 final lifecycle validation - September 26, 2026 BRT

This session validated the final PR head after the review corrections. It was
not a controlled before/after performance capture.

- Source commit:
  `11591e0bca00e0ee5b62ddb55cd465673885dd73`.
- Build SHA-256:
  `040570BC6DF2FFEBFA73DD9854903E8BC0F206DE48B69EED321095E5258EE095`.
- ReferenceText EventItem prefetch remained active through
  `2026-09-26T23:10:55.217-03:00`, immediately before the manual unload.
- Dalamud completed unload from `23:10:55.797` through `23:10:56.825` and
  completed reload from `23:11:02.915` through `23:11:05.130`.
- Database initialization, cache preloads, handlers, and overlays completed
  normally after reload. ReferenceText prefetch restarted its bounded scan,
  passed the prior row position, and translated row `2001322` by `23:13:11`.
- The validation window contained no Echoglossian error, cancellation,
  disposed-object, SQLite, coordinator, capacity, or shutdown-rejection
  exception.
- Google Translator continued to return known empty results for some inputs,
  and Dalamud recorded several frame hitch warnings. Neither condition caused
  an unload/reload failure or a stalled prefetch queue.

The manual lifecycle regression is therefore closed for the final DB-2 code.
The controlled performance measurements listed under **Required capture**
remain pending, and this session makes no performance claim.

## DB-7A idle-overlay investigation - November 30, 2026 BRT

The user observed an approximately 100 FPS to 75 FPS drop with Echoglossian
enabled while no explicit translated window was open. This was also observed
before `_AreaText` support, so the Area Toast consumer was not treated as the
cause without evidence.

Read-only inspection established:

- `maptexts` contained 4,612 complete rows and zero incomplete rows for the
  active English to Brazilian Portuguese Google scope;
- the map rows were last populated between November 29 at 23:31 and November
  30 at 02:41 BRT, so the idle-session drop was not concurrent with continuous
  MapText persistence;
- `Echoglossian.log` contained 2,677 reference translation calls across the
  inspected period, but only one call in the final short session before the
  plugin was disabled;
- the active configuration selected overlay presentation for several surfaces
  even while their addons were absent.

The per-frame `BuildUi` path called each enabled registration's
`SyncBeforeDraw` before checking whether that overlay had published content.
For absent Talk-family addons, `TrySyncOverlayToAddon` fell back to scanning
the complete loaded-addon list. Toast fallbacks could scan that list twice per
surface. With multiple hidden overlay surfaces enabled, this repeated many
full addon-list traversals on every draw frame.

The correction checks the atomically published display flag first and skips
ordinary hidden-overlay synchronization. NamePlate has an explicit exception
because its distance-aware synchronization can itself publish a new frame.
The UI thread also no longer waits on the overlay semaphore merely to inspect
the display flag.

This is a code-level root-cause correction, not yet a controlled performance
claim. The exact same-scene enabled/disabled in-game comparison remains the
required gate for median, p95 and p99 frame time and observed FPS range.

## DB-7A visible-overlay render investigation - November 30, 2026 BRT

The first in-game follow-up confirmed that the idle FPS regression was fixed:
the drop now occurred only while an overlay was actually visible. Inspection
of the shared renderer then found work whose lifetime incorrectly matched the
draw frame instead of the published overlay content:

- already normalized text was normalized again during every visible frame;
- the same text was split into a new line array during every visible frame;
- every non-empty line was measured twice through `ImGui.CalcTextSize`;
- the renderer synchronously waited on the overlay semaphore twice, including
  while it emitted the complete ImGui body;
- repeated addon publications advanced overlay versions even when text, title,
  presentation, and visibility had not changed.

The correction makes normalized text and line state an immutable publication
snapshot. Text and rich swap presentation update that snapshot through atomic
compare-and-exchange operations, so the renderer never waits on the publisher.
Repeated identical publications are idempotent, display-safe text takes a
zero-allocation normalization fast path, and plain-text measurement visits each
line once.

The synchronous hot-path audit now reports 154 findings and removes both
`TranslationOverlayRenderer` blocking-wait findings. Unit and Mock validation
cover snapshot reuse, presentation preservation, renderer lock ownership, and
host startup. The remaining acceptance gate is the same-scene in-game test with
one static overlay visible, comparing the plugin enabled and disabled before an
FPS or frame-time improvement is claimed.

## DB-7A generated hover-tooltip render investigation - November 30, 2026 BRT

The native `TooltipAddon` anchored presentation already uses the shared
`TranslationOverlayRenderer` and therefore receives the visible-overlay
snapshot correction above. Generated quest, map, and list hover tooltips use a
separate direct ImGui path owned by `HoverTooltipManager`.

Inspection of that direct path found three additional frame-lifetime costs:

- identical registrations replaced their entry state to refresh its lifetime;
- title and body wrapping plus line splitting repeated on every visible frame;
- stale-entry cleanup performed a second traversal of all registrations on
  every draw frame.

The correction retains immutable registration and prepared-text state while an
entry is unchanged, refreshes only an atomic timestamp, and reuses prepared
title and body lines across frames and geometry-only updates. Stale cleanup is
limited to once per second while preserving the 30-second lifetime. RTL
tooltips continue to use `RtlTexturePresentationService` and its shared texture
cache; no parallel texture cache or rendering pipeline was introduced.

The additional in-game gate is to keep one generated hover tooltip, such as a
ToDoList quest or AreaMap quest tooltip, visible for at least one minute in the
same scene and compare frame rate with the cursor moved away from that target.

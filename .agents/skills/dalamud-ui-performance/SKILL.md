---
name: dalamud-ui-performance
description: Diagnose and prevent FPS loss, stutter and repeated reads, translations, layout passes or writes in Echoglossian HUD, addon lifecycle and hover callbacks. Use when changing work that can run every frame or after a native repaint.
---

# Repaint-heavy Dalamud UI

## Trace one update

Start with the owning handler's registrations and follow the calls through the
shared helpers. Identify who produces the text, which callback sees the final
nodes, and which values the game consumes before that callback. Include
Framework updates, addon refresh, requested update, draw and hover. Several
of these callbacks can describe one repaint. Check for duplicate registrations
after reload and writes that trigger another requested update.

Inspect the active `Echoglossian.log` and use `/egloaddonprobe <addon>` around
the transition. Compare a clean capture, a translated capture and a repaint.
Check addon instance, component path, node IDs, full source, displayed bytes,
font, scale, slot, background and hit area. A clipped label and its full
`AtkValue` may represent one field. A repeated log line alone cannot measure
frame cost. Turn probes off before comparing FPS.

## Keep the common path small

1. Check the feature, effective display mode, owner and lifecycle first.
   Coalesce events that describe one update. Use the live addon supplied by
   the event. Keep writes to input arrays or values in the phase where the
   game consumes them. Inspect rendered nodes after the game assigns them.
2. On an unchanged draw, return before tree traversal, string decoding, LINQ,
   normalization, sheet access, DB admission, tooltip rebuilding or logging.
   If the game can silently reset the UI, bound a targeted check by elapsed
   time. If the game overwrites a field each update, compare just that live
   field. A blind delay can leave a visible untranslated frame.
3. Use the canonical identity and existing cache for the surface. Include
   source, target, engine policy and any content/version constraints. For a
   quest title, use the agent's quest ID and the shared QuestPlate lookup.
   Objective counts, timers and an ellipsized translation cannot identify a
   new quest. Keep only the active presentation in the handler.
4. On a miss, reuse the shared in-flight request and failure policy. Separate
   a pending lookup from an empty result. Check known failures before queue
   admission. Retry on publication, changed input or a bounded cooldown.
   Keep waits, sheet enumeration and persistence off the framework thread.
   Carry managed data to workers, then recheck the live owner and source
   before applying a result on the framework thread.
5. Compare text and geometry separately. Measure the full replacement with
   the live font when text or style changes. Cache a successful fit even
   when growth is zero. Reapply absolute sizes only to changed fields.
   Capture widths before resizing a parent because anchors can resize its
   children. Avoid feeding an expanded size back in as the original.
6. Reacquire nodes from the current component before using saved addresses.
   On a rebuild, discard stale pointers. On hide, disable, mode change or
   unload, restore only owned values still present in the same live instance.
   Overlay-only must leave the game untouched. In swap, keep the full
   original for hover. Update hover when bounds or content change and
   respect the shared manager's entry lifetime.

## Prove the fix

Use a deterministic clock and counters in the existing tests or Mock harness.
Report the number of callbacks and the numbers of actual reads, cache lookups,
requests, measurements, setters and hover registrations relevant to the bug.
Avoid permanent per-frame diagnostics. Compare the same inputs before and
after the change when possible.

| Replay | Check |
| --- | --- |
| Warm the HUD, then repeat draw and paired update events | Work stays bounded. Stable fields receive zero further native writes. |
| Reset only the background, then replace or truncate the label | Repair just the drift. Reuse the translation and measured geometry. |
| Change quest, language, mode or owner while a result is pending | Old results and stale node addresses cannot affect the new content. |
| Delay, fail or return an empty translation | No retry storm, repeated notification or translation of plugin output. |
| Hide, reopen, disable and unload | Original owned fields return, game changes survive and overlay-only stays read-only. |

Run the branch's build and test commands from `AGENTS.md`. State which
native calls were simulated. For an in-game comparison, hold scene, HUD
scale, mode and frame cap fixed. Compare frame time with the feature on and
off, then repeat across a zone change. Keep counter results separate from
measured game FPS.

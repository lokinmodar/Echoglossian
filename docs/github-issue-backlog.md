# GitHub Issue Backlog

Snapshot date: 2026-12-22

This document is the operational snapshot for open issues in
[`lokinmodar/Echoglossian`](https://github.com/lokinmodar/Echoglossian/issues).
GitHub remains the source of truth for issue state and comments. Published
release history belongs in [`CHANGELOG.md`](../CHANGELOG.md), not in this file.

## Published Release Baseline

- Release: [`v4.2601.1221.0006`](https://github.com/lokinmodar/Echoglossian/releases/tag/v4.2601.1221.0006)
- Product commit: `75114d3c2f9fc3d42ccd44382607cb0eae568ae6`
- Official submission: [`goatcorp/DalamudPluginsD17#9743`](https://github.com/goatcorp/DalamudPluginsD17/pull/9743)
- D17 status: merged and live in the stable feed on 2026-12-22
- D17 merge commit: `52b0986c2c1ffcc9fff347b758932ffb2fb21996`
- Open issues at the current audit head: 19
- Focused open issues besides the living tracker [#12](https://github.com/lokinmodar/Echoglossian/issues/12): 18

## Current `v4-series` Delta

- The stable release matches the `v4-series` product commit at the time of this audit.
- [PR #320](https://github.com/lokinmodar/Echoglossian/pull/320) ships fixes for `JournalDetail` reflow, duty and FATE objectives, FATE notifications, map tooltips, and `ScenarioTree` titles. It supersedes the narrower reflow [PR #193](https://github.com/lokinmodar/Echoglossian/pull/193).
- The Talk layout and translation report [#326](https://github.com/lokinmodar/Echoglossian/issues/326) remains open.

## Recently Resolved Fronts

These closures still define the current known-issues baseline and remain the
most relevant resolved fronts to reference during follow-up triage.

| Issue | Published resolution |
| --- | --- |
| [#319 FATE notification and map tooltip layout](https://github.com/lokinmodar/Echoglossian/issues/319) | Keeps FATE banners centered and resizes reused map tooltips to fit their current text. |
| [#282 Duty objectives in `_ToDoList`](https://github.com/lokinmodar/Echoglossian/issues/282) | Translates live duty objectives and keeps counters and stage changes visible. |
| [#181 Native text flags and `JournalDetail` reflow](https://github.com/lokinmodar/Echoglossian/issues/181) | Completes the follow-up for switching quests, scrolling through the full history, and restoring original text. |
| [#286 Native LTR glyph fallback](https://github.com/lokinmodar/Echoglossian/issues/286) | The previous stable release added configurable native fonts and bundled Noto fallback. |
| [#258 Runtime DB access and prefetch architecture](https://github.com/lokinmodar/Echoglossian/issues/258) | DB-7 through DB-9 complete the async runtime migration and enforce the database audit in CI. In the recorded DB-9 capture, the recurring two-second hitch observed before the migration stopped recurring. |
| [#283 System locale and Crowdin pipeline](https://github.com/lokinmodar/Echoglossian/issues/283) | Auto mode follows the Windows display language, preserves explicit overrides, falls back to English, and ships the reviewed Crowdin resources. |
| [#294 Inconsistent map location names](https://github.com/lokinmodar/Echoglossian/issues/294) | Sheet-backed map translations are reused across consumers, and the AreaMap native refresh keeps translated labels on recreated nodes. |
| [#270 Quest and map surfaces cannot be disabled with dialogue-only LLM override](https://github.com/lokinmodar/Echoglossian/issues/270) | The published runtime signature and addon-handler registration invalidation now include the dialogue-only override inputs plus Journal, JournalDetail, JournalAccept, JournalResult, RecommendList, and AreaMap toggles, so disabling those surfaces rebuilds the correct runtime state and avoids unwanted token usage. |
| [#214 First dialogue speaker context](https://github.com/lokinmodar/Echoglossian/issues/214) | The published dialogue flow carries the visible speaker through the first translation request and supplements it with persisted quest interlocutor metadata or a unique live-actor fallback when prior conversation history is unavailable. |
| [#252 Prompt and glossary behavior with LLM dialogue translation](https://github.com/lokinmodar/Echoglossian/issues/252) | The published flow protects configured exact glossary terms, persists LLM prompt edits through the shared save path, and refreshes structured dialogue glossaries asynchronously. Existing persisted translations still require explicit retranslation to pick up changed prompt or glossary settings. |
| [#264 `_BattleTalk` height accumulates, width drifts, and `_MiniTalk` background baseline leaks`](https://github.com/lokinmodar/Echoglossian/issues/264) | The published release now restores clean native `_BattleTalk` and `_MiniTalk` baselines after translated reuse, allows `_BattleTalk` vertical growth only when translated height exceeds the clean baseline, and preserves the game's horizontal geometry ownership in `_BattleTalk`. |
| [#246 `_MiniTalk` native bubble dimensions regress in `Native` and `Swap` modes`](https://github.com/lokinmodar/Echoglossian/issues/246) | The published follow-up release now isolates the compact detached-container baseline preference to `_MiniTalk_`, preventing recycled oversized bubble slots from stretching later translated balloons while keeping the shared tooltip and toast behavior unchanged. |
| [#15 ActionDetail / ItemDetail tooltip translation](https://github.com/lokinmodar/Echoglossian/issues/15) | The DB-first structured tooltip flow is active in production with cache-gap prefetch, source-id binding, atomic detail updates, and native/overlay ownership safeguards. |
| [#68 Selection dialogs and other specific surfaces](https://github.com/lokinmodar/Echoglossian/issues/68) | `SelectYesNo`, `SelectOk`, `SelectString`, `SelectIconString`, and `CutSceneSelectString` are shipped; the historical `ChatBubble` entry is covered by the production `_MiniTalk` / `MiniTalk` runtime. |
| [#103 Interactible WorldObjects](https://github.com/lokinmodar/Echoglossian/issues/103) | Eligible nameplate/world-object presentation now supports native translation plus distance-aware overlay fallback with configurable scaling, fading, and cutoff behavior. |
| [#206 `{targetLanguage}` preview](https://github.com/lokinmodar/Echoglossian/issues/206) | Prompt preview and runtime target-language state now use the configured target language instead of falling back to Japanese. |
| [#217 Diacritics fallback metadata](https://github.com/lokinmodar/Echoglossian/issues/217) | Native replacement eligibility is represented by explicit language metadata while remaining opt-in and excluded from overlay and texture-backed presentation. |
| [#230 Position-aware toast controls](https://github.com/lokinmodar/Echoglossian/issues/230) | Toast behavior can be configured by toast type and runtime placement without breaking native, overlay, or swap semantics. |
| [#231 Quest retriggering, cache invalidation, and UI reapplication](https://github.com/lokinmodar/Echoglossian/issues/231) | Quest-family state refreshes across acceptance, progression, language changes, recycled addons, and partial translation availability. |
| [#232 Remaining `Journal*` and recommendation-family surfaces](https://github.com/lokinmodar/Echoglossian/issues/232) | Translation application was restored across the remaining Journal, recommendation, scenario, and related quest consumers. |
| [#233 Surface-aware translation logging](https://github.com/lokinmodar/Echoglossian/issues/233) | Translation diagnostics identify the requesting surface/runtime for requests, reuse, skips, failures, and application decisions. |
| [#234 Google AI Studio compatibility](https://github.com/lokinmodar/Echoglossian/issues/234) | The Google provider audit, configuration-label clarification, and compatible model-selection follow-up are published. |
| [#139 Arabic Translation Support](https://github.com/lokinmodar/Echoglossian/issues/139) | Plugin-owned overlays and hover tooltips support Arabic and other RTL or complex-script languages through texture-backed shaping, bidi ordering, right alignment, adaptive sizing, and bounded caches. Native FFXIV UI RTL remains separate Phase B research. |
| [#174 Retranslate saved texts](https://github.com/lokinmodar/Echoglossian/issues/174) | Translation reuse and persistence are scoped by client source language, target language, and engine policy. Language changes invalidate incompatible runtime state and permit explicit retranslation. |
| [#189 MSQ bar and mission windows untranslated](https://github.com/lokinmodar/Echoglossian/issues/189) | Quest-family handlers use source-scoped state and incremental application across `ScenarioTree`, `RecommendList`, `JournalAccept`, `JournalDetail`, and `ToDoList`. |
| [#204 OpenRouter not translating](https://github.com/lokinmodar/Echoglossian/issues/204) | Shared prompt expansion performs one safe placeholder pass and no longer reinterprets placeholder-like content introduced by an earlier replacement. |
| [#207 ToDoList not translating](https://github.com/lokinmodar/Echoglossian/issues/207) | `ToDoList` applies available translations without waiting for every visible quest and scopes runtime state to the current source and target languages. |
| [#274 Arabic Text / RTL letters print incorrectly](https://github.com/lokinmodar/Echoglossian/issues/274) | The published `v4.2601.0829.2219` release keeps configured target-language identity authoritative through translator selection and overlay presentation, fixing the Arabic RTL overlay rendering path that was producing incorrect letter order and shaping. |

## Additional Recent Closures

| Issue | Resolution |
| --- | --- |
| [#179 CharacterPanelRefined compatibility analysis](https://github.com/lokinmodar/Echoglossian/issues/179) | Closed as a duplicate. The crash reproduction and remaining compatibility investigation are tracked in [#173](https://github.com/lokinmodar/Echoglossian/issues/173). |
| [#215 Dev-only ImGui preview host](https://github.com/lokinmodar/Echoglossian/issues/215) | Closed automatically by merged PR [#223](https://github.com/lokinmodar/Echoglossian/pull/223), which added the isolated standalone previewer, shared overlay rendering, font and RTL preview support, and screenshot export. Current `v4-series` later extended that closed front in PR [#227](https://github.com/lokinmodar/Echoglossian/pull/227) with unified ImGui previewer Phase 1 for the real Config, DB Manager, and Translator Metrics windows. |
| [#172 Quest and NPC dialogue layout, untranslated FATE text](https://github.com/lokinmodar/Echoglossian/issues/172) | Closed as a duplicate. The prior release addressed dialogue wrapping. [PR #320](https://github.com/lokinmodar/Echoglossian/pull/320) addresses the FATE tracker reproduction. |

## Open Issues Grouped By Problem Type

### Meta Tracking And Living Documentation

| Issue | Current reason |
| --- | --- |
| [#12 Current known issues](https://github.com/lokinmodar/Echoglossian/issues/12) | Living meta-tracker that should stay open and mirror the real current plugin state, recent closures, and the focused open fronts that matter to users. |

### Quest-Family Runtime And Surfaces

| Issue | Current reason |
| --- | --- |
| [#104 Unending Journey](https://github.com/lokinmodar/Echoglossian/issues/104) | Planned quest-surface coverage remains undelivered. |
| [#237 Guildleves](https://github.com/lokinmodar/Echoglossian/issues/237) | Add translation coverage for the `GuildLeve` addon with current persistence, cache, and native/overlay/swap semantics. |

### Reference-Text And Sheet Coverage

| Issue | Current reason |
| --- | --- |
| [#238 Triple Triad card text](https://github.com/lokinmodar/Echoglossian/issues/238) | Add sheet-backed translation and version-aware reuse for names and descriptions from `TripleTriadCard`. |
| [#325 The Unending Codex](https://github.com/lokinmodar/Echoglossian/issues/325) | Translate unlocked lore entry titles and bodies in the configured display mode. Verify selection changes, long entries, and reopening in game. |

### Overlay, Native Text, And Presentation Behavior

| Issue | Current reason |
| --- | --- |
| [#326 Native Talk layout and untranslated dialogue](https://github.com/lokinmodar/Echoglossian/issues/326) | Reproduce the incorrect text-box width and untranslated dialogue with the recommended Google setup for Brazilian Portuguese. |

### Translation Engines, Prompts, And Provider Support

| Issue | Current reason |
| --- | --- |
| [#148 Structured LLM input/output](https://github.com/lokinmodar/Echoglossian/issues/148) | Track the structured request/response strategy, metadata, Auto/Structured/PlainText selection, fallback, and optional session contract. #311 and #312 reuse the shared glossary and have separate acceptance criteria. |
| [#171 DeepSeek authentication and runtime failures](https://github.com/lokinmodar/Echoglossian/issues/171) | Retest DeepSeek with current logs. |
| [#176 Local LLM latency in LM Studio](https://github.com/lokinmodar/Echoglossian/issues/176) | Keep the LM Studio capture-to-display reproduction and compare stage timings with the latency investigation in #295. |
| [#209 Dialogue context controls](https://github.com/lokinmodar/Echoglossian/issues/209) | Provide a way to disable or limit local-LLM dialogue context. Related to the timing investigations in #176 and #295. |
| [#212 DeepL `TooManyRequests`](https://github.com/lokinmodar/Echoglossian/issues/212) | The supplied log indicates provider rate limiting. Backoff, classification, and user-facing behavior need focused triage. |
| [#295 Ollama latency and stale `TextTalk` results](https://github.com/lokinmodar/Echoglossian/issues/295) | Coordinate capture, provider, and display timing with #176. Verify separately that a completed translation for an older dialogue cannot replace the visible dialogue. Context controls are tracked in #209. |
| [#311 Optional LLM review after machine translation](https://github.com/lokinmodar/Echoglossian/issues/311) | Add an opt-in glossary-aware LLM pass over a primary engine's draft with its own fallback. See #148 for the shared glossary and #312 for local replacements. |
| [#312 JSON glossary replacement for non-LLM engines](https://github.com/lokinmodar/Echoglossian/issues/312) | Apply deterministic local replacements using the shared glossary in #148. The optional LLM pass is tracked in #311. |
| [#323 LLM reasoning effort](https://github.com/lokinmodar/Echoglossian/issues/323) | Let users select reasoning effort per supported provider and model, including the dialogue override. |

### Compatibility, Diagnostics, And UX Polish

| Issue | Current reason |
| --- | --- |
| [#173 CharacterPanelRefined incompatibility](https://github.com/lokinmodar/Echoglossian/issues/173) | Reproduce the crash when opening the Character panel with Character translation and CharacterPanelRefined enabled. Includes the compatibility investigation from #179. |
| [#192 Configuration screenshots](https://github.com/lokinmodar/Echoglossian/issues/192) | Documentation and UI enhancement has not been implemented. |
| [#239 Generic batched translation fallback hardening](https://github.com/lokinmodar/Echoglossian/issues/239) | The published narrow fix rejects unchanged batch echoes, but structured transport, provider-echo classification, and negative-result cooldown remain open. |

### Translation Data, Performance, Scheduling, And Persistence Architecture

| Issue | Current reason |
| --- | --- |
| [#290 Plan validated custom translation package support without a parallel pipeline](https://github.com/lokinmodar/Echoglossian/issues/290) | Design versioned, validated community translation packages that reuse the existing DB, cache, translation, native, and overlay paths without creating a second queue or persistence pipeline. |

## Complete Open-Issue Inventory

This table lists all 19 open issues at the snapshot date, including the living meta-tracker [#12](https://github.com/lokinmodar/Echoglossian/issues/12).

| Problem type | Issues | Count |
| --- | --- | ---: |
| Meta tracking and living documentation | #12 | 1 |
| Quest-family runtime and surfaces | #104, #237 | 2 |
| Reference-text and sheet coverage | #238, #325 | 2 |
| Overlay, native text, and presentation behavior | #326 | 1 |
| Translation engines, prompts, and provider support | #148, #171, #176, #209, #212, #295, #311, #312, #323 | 9 |
| Compatibility, diagnostics, and UX polish | #173, #192, #239 | 3 |
| Translation data, performance, scheduling, and persistence architecture | #290 | 1 |
| **Total open at snapshot** |  | **19** |

## Next Actions

1. Triage the runtime reports in [#326](https://github.com/lokinmodar/Echoglossian/issues/326) and [#295](https://github.com/lokinmodar/Echoglossian/issues/295) with logs and focused reproduction evidence.
2. Track the additional glossary behaviors in [#311](https://github.com/lokinmodar/Echoglossian/issues/311) and [#312](https://github.com/lokinmodar/Echoglossian/issues/312).
3. Plan [#290](https://github.com/lokinmodar/Echoglossian/issues/290) on top of the existing DB, cache, and translation architecture.
4. Continue the remaining structured LLM and provider-hardening work in [#148](https://github.com/lokinmodar/Echoglossian/issues/148) and [#239](https://github.com/lokinmodar/Echoglossian/issues/239).
5. Re-run the open-issue audit and refresh [#12](https://github.com/lokinmodar/Echoglossian/issues/12) when issue state changes or the next release is published.

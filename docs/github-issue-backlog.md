# GitHub Issue Backlog

Snapshot date: 2026-11-29

This document is the operational snapshot for open issues in
[`lokinmodar/Echoglossian`](https://github.com/lokinmodar/Echoglossian/issues).
GitHub remains the source of truth for issue state and comments. Published
release history belongs in [`CHANGELOG.md`](../CHANGELOG.md), not in this file.

## Published Release Baseline

- Release: [`v4.2601.1128.2348`](https://github.com/lokinmodar/Echoglossian/releases/tag/v4.2601.1128.2348)
- Product commit: `d8490cc6522df3ae7d40a5cfb1829a881311fce9`
- Official submission: [`goatcorp/DalamudPluginsD17#9625`](https://github.com/goatcorp/DalamudPluginsD17/pull/9625)
- D17 status: approved and merged on 2026-11-29
- D17 merge commit: `d68290cb9df8514778cdbf1b21ab999d67a642ca`
- Open issues at the current audit head: 24
- Focused open issues besides the living tracker [#12](https://github.com/lokinmodar/Echoglossian/issues/12): 23

## Current `v4-series` Delta

- Audit head: `origin/v4-series` at `a2ac7b3bf248a8397fd3bb9d09a978b7b3a200e1`
- Latest tagged and officially published runtime build on `v4-series`: `v4.2601.1128.2348` at `d8490cc6522df3ae7d40a5cfb1829a881311fce9`
- The published release completed DB-1 through DB-6 and UI-A of [#258](https://github.com/lokinmodar/Echoglossian/issues/258). PR [#292](https://github.com/lokinmodar/Echoglossian/pull/292) delivered DB-5, and PR [#297](https://github.com/lokinmodar/Echoglossian/pull/297) delivered DB-6 after in-game validation.
- DB-6 reduced the scripted audit from 206 to 189 findings and left zero DB-6 findings. Issue [#258](https://github.com/lokinmodar/Echoglossian/issues/258) remains open.
- DB-7A dialogues on PR [#303](https://github.com/lokinmodar/Echoglossian/pull/303) are integrated. The current baseline is 154 findings with 87 in DB-7. DB-7B PR [#305](https://github.com/lokinmodar/Echoglossian/pull/305) reduces its branch audit to 134 findings with 67 in DB-7 and is pending exact-DLL in-game validation. DB-7C remains scoped to LLM capabilities, failures and translators, followed by DB-7D for residual helpers and DB-7 audit closure.
- The current `v4-series` source includes the validated DB-7A runtime while DB-7B remains unmerged at its user-test gate.
- Issue [#12](https://github.com/lokinmodar/Echoglossian/issues/12) remains the living known-issues tracker and should stay aligned with this document whenever focused issue state changes materially.
- Publication of `v4.2601.1128.2348` completed the DB-5 and DB-6 persistence stages from [#258](https://github.com/lokinmodar/Echoglossian/issues/258) and shipped the reused Journal reward and HUD Gil tooltip geometry stabilization. The issue remains open for DB-7 and DB-8.
- The former inventory entry #203 no longer resolves through the GitHub issue API and returns HTTP 404. It is omitted from the open inventory without claiming a verified resolution or closure reason.
- Publication of `v4.2601.0829.2219` completed the configured-target-language synchronization and Arabic RTL overlay fix for [#274](https://github.com/lokinmodar/Echoglossian/issues/274), and the issue was closed with the published-version confirmation on 2026-08-30.
- Publication of `v4.2601.0816.1235` completed the remaining prompt-persistence and asynchronous glossary-refresh work for [#252](https://github.com/lokinmodar/Echoglossian/issues/252), resolved the per-surface toggle regression from [#270](https://github.com/lokinmodar/Echoglossian/issues/270), and added shutdown-safe live-model discovery cancellation.
- Publication of `v4.2601.0815.1339` completed first-line speaker context recovery from [#214](https://github.com/lokinmodar/Echoglossian/issues/214) and the exact dialogue-glossary preservation defect from [#252](https://github.com/lokinmodar/Echoglossian/issues/252), while broader structured LLM work remains tracked in [#148](https://github.com/lokinmodar/Echoglossian/issues/148).
- Publication of `v4.2601.0809.2000` completed the `_BattleTalk` and `_MiniTalk` stale native-layout stabilization from [#264](https://github.com/lokinmodar/Echoglossian/issues/264), including BattleTalk horizontal-geometry preservation plus the dialogue-family and `Translation Display Mode` label corrections that shipped with that pass.
- Publication of `v4.2601.0809.0046` completed the plugin UI culture-loading correction from [PR #260](https://github.com/lokinmodar/Echoglossian/pull/260), including explicit locale selection and locale-specific resource fallback safeguards.
- Publication of `v4.2601.0807.1730` completed the recycled `_MiniTalk` follow-up for [#246](https://github.com/lokinmodar/Echoglossian/issues/246).
- Performance and persistence architecture work remains tracked in [#258](https://github.com/lokinmodar/Echoglossian/issues/258). DB-7B is at its in-game gate, and the MainCommand plus MainCommandCategory sheet-backed conversion is intentionally reserved for a separate reviewable PR before DB-7C and DB-7D continue.
- Draft PR [#193](https://github.com/lokinmodar/Echoglossian/pull/193) remains open only as a separate follow-up if the narrower native `JournalDetail` translated-text reflow work is still wanted.
- The open-issue inventory remains grouped by problem type instead of by workflow state so the remaining work is easier to prioritize by subsystem.

## Recently Resolved Fronts

These closures still define the current known-issues baseline and remain the
most relevant resolved fronts to reference during follow-up triage.

| Issue | Published resolution |
| --- | --- |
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
| [#215 Dev-only ImGui preview host](https://github.com/lokinmodar/Echoglossian/issues/215) | Closed automatically by merged PR [#223](https://github.com/lokinmodar/Echoglossian/pull/223), which added the isolated standalone previewer, shared overlay rendering, font and RTL preview support, and screenshot export. Current `v4-series` later extended that closed front in PR [#227](https://github.com/lokinmodar/Echoglossian/pull/227) with unified ImGui previewer Phase 1 for the real Config, DB Manager, and Translator Metrics windows. |
| [#181 Prevent TextNode Flags corruption while reading them](https://github.com/lokinmodar/Echoglossian/issues/181) | Closed on 2026-07-18 after the read-only flag corruption fix was accepted. Draft PR [#193](https://github.com/lokinmodar/Echoglossian/pull/193) remains open only as a separate follow-up for narrower native `JournalDetail` translated-text reflow work. |

## Open Issues Grouped By Problem Type

### Meta Tracking And Living Documentation

| Issue | Current reason |
| --- | --- |
| [#12 Current known issues](https://github.com/lokinmodar/Echoglossian/issues/12) | Living meta-tracker that should stay open and mirror the real current plugin state, recent closures, and the focused open fronts that matter to users. |

### Quest-Family Runtime And Surfaces

| Issue | Current reason |
| --- | --- |
| [#104 Unending Journey](https://github.com/lokinmodar/Echoglossian/issues/104) | Planned quest-surface coverage remains undelivered. |
| [#171 DeepSeek, mission text, layout, and tracker progression](https://github.com/lokinmodar/Echoglossian/issues/171) | After the 2026-07-18 split, keep this mixed issue focused on the DeepSeek authentication/runtime side and any remaining mission-text symptom that still lacks its own isolated repro. |
| [#172 Google layout and untranslated quest/FATE text](https://github.com/lokinmodar/Echoglossian/issues/172) | After the 2026-07-18 split, keep this mixed issue only for still-unsplit quest/FATE or selection-dialog repros. The tracker-progression and Journal/recommendation follow-up work moved out to focused issues. |
| [#237 Guildleves](https://github.com/lokinmodar/Echoglossian/issues/237) | Add translation coverage for the `GuildLeve` addon with current persistence, cache, and native/overlay/swap semantics. |
| [#282 Dungeon duty objectives in `ToDoList` are not translated reliably](https://github.com/lokinmodar/Echoglossian/issues/282) | Isolate the duty-objective capture and runtime-identity gap without reopening the broader completed `ToDoList` front from #207. |
| [#294 Location names on map not translating consistently](https://github.com/lokinmodar/Echoglossian/issues/294) | Reproduce and correct inconsistent AreaMap location, service, and area-transition label translation under the current native path. |

### Reference-Text And Sheet Coverage

| Issue | Current reason |
| --- | --- |
| [#238 Triple Triad card text](https://github.com/lokinmodar/Echoglossian/issues/238) | Add sheet-backed translation and version-aware reuse for names and descriptions from `TripleTriadCard`. |

### Overlay, Native Text, And Presentation Behavior

| Issue | Current reason |
| --- | --- |
| [#167 Overlay-only dialogue glitches](https://github.com/lokinmodar/Echoglossian/issues/167) | Still awaiting a fresh retest with display mode, screenshot, and log if native text continues to change or glitch. |
| [#175 Overlay problem](https://github.com/lokinmodar/Echoglossian/issues/175) | Still awaiting a fresh retest with saved display mode, affected addon, and startup/runtime log if the overlay remains absent. |
| [#286 Investigate native LTR glyph fallback using bundled Echoglossian fonts](https://github.com/lokinmodar/Echoglossian/issues/286) | Investigate a bounded native FFXIV UI glyph-fallback path for bundled LTR fonts while preserving game-native glyphs and leaving overlay and RTL behavior unchanged. |

### Translation Engines, Prompts, And Provider Support

| Issue | Current reason |
| --- | --- |
| [#148 Structured LLM input/output](https://github.com/lokinmodar/Echoglossian/issues/148) | The published release adds speaker metadata, deterministic glossary protection, and capability-aware structured requests, but the broader requested Auto/Structured/PlainText strategy, fallback, and optional session contract remains incomplete. |
| [#176 Local LLM latency](https://github.com/lokinmodar/Echoglossian/issues/176) | The reported approximately one-second overhead still needs focused profiling and acceptance evidence. |
| [#209 Dialogue context controls](https://github.com/lokinmodar/Echoglossian/issues/209) | User-facing disable or limit controls for local LLM context are not implemented. |
| [#212 DeepL `TooManyRequests`](https://github.com/lokinmodar/Echoglossian/issues/212) | The supplied log indicates provider rate limiting. Backoff, classification, and user-facing behavior need focused triage. |
| [#293 Echoglossian, English-Spanish translation](https://github.com/lokinmodar/Echoglossian/issues/293) | Reproduce the reported Google native-only no-translation path with client language, target language, surface, and runtime log evidence. |
| [#295 Increasing Ollama latency and stale `TextTalk` dialogue results](https://github.com/lokinmodar/Echoglossian/issues/295) | Profile growing local-provider latency and ensure stale dialogue completions cannot replace the current visible dialogue. |

### Plugin UI Localization And Resource Pipeline

| Issue | Current reason |
| --- | --- |
| [#283 Load RESX resources from the system locale and correct the Crowdin pipeline](https://github.com/lokinmodar/Echoglossian/issues/283) | Align plugin-owned UI resource culture and English fallback with the system locale while correcting Crowdin synchronization without conflating it with translation target or game language. |

### Compatibility, Diagnostics, And UX Polish

| Issue | Current reason |
| --- | --- |
| [#173 CharacterPanelRefined incompatibility](https://github.com/lokinmodar/Echoglossian/issues/173) | Originating user report remains unverified against the compatibility work requested by #179. |
| [#179 CharacterPanelRefined analysis](https://github.com/lokinmodar/Echoglossian/issues/179) | Explicit compatibility engineering task remains incomplete. |
| [#192 Configuration screenshots](https://github.com/lokinmodar/Echoglossian/issues/192) | Documentation and UI enhancement has not been implemented. |
| [#239 Generic batched translation fallback hardening](https://github.com/lokinmodar/Echoglossian/issues/239) | The published narrow fix rejects unchanged batch echoes, but structured transport, provider-echo classification, and negative-result cooldown remain open. |

### Translation Data, Performance, Scheduling, And Persistence Architecture

| Issue | Current reason |
| --- | --- |
| [#258 Runtime DB access and prefetch architecture](https://github.com/lokinmodar/Echoglossian/issues/258) | DB-1 through DB-7A are integrated. DB-7B PR #305 is pending in-game validation at 134 total and 67 DB-7 findings. MainCommand sheet-backed canonicalization remains a separate bounded follow-up, then DB-7C and DB-7D complete the audit. |
| [#290 Plan validated custom translation package support without a parallel pipeline](https://github.com/lokinmodar/Echoglossian/issues/290) | Design versioned, validated community translation packages that reuse the existing DB, cache, translation, native, and overlay paths without creating a second queue or persistence pipeline. |

## Complete Open-Issue Inventory

This table is the countable audit of all 24 open issues at the snapshot date, including the living meta-tracker [#12](https://github.com/lokinmodar/Echoglossian/issues/12).

| Problem type | Issues | Count |
| --- | --- | ---: |
| Meta tracking and living documentation | #12 | 1 |
| Quest-family runtime and surfaces | #104, #171, #172, #237, #282, #294 | 6 |
| Reference-text and sheet coverage | #238 | 1 |
| Overlay, native text, and presentation behavior | #167, #175, #286 | 3 |
| Translation engines, prompts, and provider support | #148, #176, #209, #212, #293, #295 | 6 |
| Plugin UI localization and resource pipeline | #283 | 1 |
| Compatibility, diagnostics, and UX polish | #173, #179, #192, #239 | 4 |
| Translation data, performance, scheduling, and persistence architecture | #258, #290 | 2 |
| **Total open at snapshot** |  | **24** |

## Next Actions

1. Validate the exact DB-7B artifact from [PR #305](https://github.com/lokinmodar/Echoglossian/pull/305), implement the MainCommand and MainCommandCategory sheet-backed follow-up as a separate reviewable PR, then execute DB-7C and DB-7D before closing the DB-7 audit.
2. Triage the concrete runtime regressions in [#282](https://github.com/lokinmodar/Echoglossian/issues/282), [#293](https://github.com/lokinmodar/Echoglossian/issues/293), [#294](https://github.com/lokinmodar/Echoglossian/issues/294), and [#295](https://github.com/lokinmodar/Echoglossian/issues/295) with logs and focused reproduction evidence.
3. Keep the resource-culture and Crowdin work in [#283](https://github.com/lokinmodar/Echoglossian/issues/283) separate from configured translation target and game-client language behavior.
4. Bound the native LTR font research in [#286](https://github.com/lokinmodar/Echoglossian/issues/286) to a compatible fallback mechanism that does not alter overlay or RTL ownership.
5. Plan [#290](https://github.com/lokinmodar/Echoglossian/issues/290) on top of the existing DB, cache, and translation architecture without a parallel runtime pipeline.
6. Continue the remaining structured LLM and provider-hardening work in [#148](https://github.com/lokinmodar/Echoglossian/issues/148) and [#239](https://github.com/lokinmodar/Echoglossian/issues/239) without reopening already published narrower fixes.
7. Decide whether open PR [#193](https://github.com/lokinmodar/Echoglossian/pull/193) should be reconciled, retargeted, or closed now that [#181](https://github.com/lokinmodar/Echoglossian/issues/181) itself is resolved.
8. Re-run the open-issue audit and refresh [#12](https://github.com/lokinmodar/Echoglossian/issues/12) whenever issue state changes again or the next runtime tranche is published.

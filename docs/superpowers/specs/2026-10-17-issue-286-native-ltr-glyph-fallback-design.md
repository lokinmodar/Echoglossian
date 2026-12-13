# Issue 286 native LTR glyph fallback design

## Axis replacement prototype

The first prototype replaced the ordinary text in Axis with the bundled Noto
Sans face for Polish, Turkish, and Vietnamese. The replacement must carry the original family's private-use and
special glyphs. The fallback design below records the original investigation
and the upstream binding baseline.

Load the Debug build while logged in, open a Talk dialogue, and run
`/egloaddonprobe axis-font`. Find the `AxisFontProbe` entries in
`Echoglossian.log`. The probe reports the Talk body family, the selected Axis
face and size, the native texture dimensions and slot count, and which composed
sample characters are absent from Axis. It rasterizes the three samples in NFC
and NFD with DirectWrite and uploads and releases a scratch kernel texture.
While logged in, use `/egloaddonprobe axis-font on` to select Noto Sans for
the loaded Axis variants, and `/egloaddonprobe axis-font off` to restore Axis.
Compare the same Talk or menu text before, during, and after the replacement.
Include a visible game icon, a private-use glyph, and a title that uses another
family. For Vietnamese, exercise both composed text and the decomposed form
with the same base vowel and combining marks. Disable the diacritics-removal
option during these checks.

The `NativeFontReplacement` entries record the prepared sizes and uploaded
pages on activation. The disable entry records replacement glyph lookups and
canonical compositions consumed by native layout. Repeat the toggle, then
try plugin reload and a return to the title screen. The client retires the
Debug session when the game rebuilds or unloads its native fonts.

### Automatic glyph fallback

Languages with a configured native glyph fallback font can use it automatically
in native and swap modes. Each native size keeps the game's glyphs, kerning,
and texture slots. The plugin builds additional glyphs only for characters
in the selected language's repertoire that are missing from the game font. An explicit custom font selection takes priority
for that family. Overlay-only languages remain gated by the language
presentation policy, including RTL and the existing CJK restrictions. Modern
Greek supports native and swap presentation through automatic glyph fallback.
The same support is available for Belarusian, classical Belarusian, Bulgarian,
Kazakh, Kyrgyz, Macedonian, Mongolian in Cyrillic, Serbian, Tajik, Tatar, and
Ukrainian.

Bosnian, Esperanto, Hawaiian, Igbo, Māori, Samoan, and Slovenian can use
native and swap presentation with the bundled Noto Sans fallback. The
bundled fallback also covers Turkmen, Uzbek in Latin and Cyrillic, Kurmanji,
Bashkir, Sakha, Buryat, Tuvan, and Russian. The Russian alphabet is already
available in the sampled Axis faces. The sampled Jupiter faces still need
fallback for Cyrillic titles.

The offline Windows check used 18 FDT variants across the five fallback
families from client data version `2026.11.25.0000.0000`. All 306
profile and variant combinations fit within one added 1024 × 1024 page per
family in the packing test, with nine game texture slots reserved. Russian
required no extra glyphs in the five sampled Axis sizes.

To validate the change in game, open a Talk dialogue and a Journal title
with custom fonts off.
Include an Igbo line with tone marks, a Samoan or Hawaiian line with macrons
and `ʻ`, and a Russian title using Jupiter. Check wrapping, the game icons,
and restoration after disabling translation.

### Korean native presentation

Select Korean and choose native or swap presentation on the desired addon.
The font profile uses the existing Noto Sans CJK KR language asset to fill
missing modern Hangul across the native text families. Overlay-only modes
keep their existing behavior. Canonically decomposed modern Hangul can reuse
the same precomposed masks at layout time.

The legacy one-channel atlas exceeded the three-slot budget for Jupiter and
Trump Gothic in offline tests. With independent masks in all four channels,
the 11,172 syllables fit at 4096 x 4096 with seven original slots reserved.
Using FDT metrics and the previously observed counts of loaded variants,
Axis and Miedinger Text used one page each, Jupiter and Jupiter Large two
each, and Trump Gothic three. The nine BGRA32 pages total 576 MiB of raw
texels under the simulated geometry. The live texture dimensions, memory
use, and rendering for the additional families still need a client pass.

### Other dedicated native text faces

Native and swap modes use the existing Noto assets for Armenian, Georgian,
Ol Chiki (Santali), Ethiopic (Tigrinya), Canadian Aboriginal syllabics
(Inuktitut and Inuinnaqtun), Japanese, and Chinese. The Chinese profiles
include Simplified Chinese, Traditional Chinese, Cantonese, and Literary
Chinese. The default fallback keeps stock game glyphs wherever the face
already covers the character, including private-use glyphs.

The CJK profiles use bounded JIS X 0208, GB2312, and Big5 repertoires as
decoded by the Windows-compatible code pages. Literary Chinese uses the
traditional repertoire with its existing Noto face. Rare ideographs and
characters outside those standards depend on the game font.

Matching variants with identical glyph coverage and geometry reuse atlas
coordinates and each own their native glyph array. In the offline simulation
with 4096 x 4096 textures and seven occupied slots, Japanese used four pages
across its five families, Simplified Chinese five, and Traditional Chinese
eight. Korean used six, down from nine before reuse. Big5 fit even in Trump
Gothic, where the previous duplicate packing exceeded the three free slots.
The smaller scripts fit the 1024 x 1024 simulation. These checks exercise font
coverage and atlas packing. Line wrapping and visual rendering on the new
profiles still need a client pass.

### Simplified Chinese client check

Select Chinese Simplified and enable native translation for Talk and Journal.
Start with **Use custom fonts** off. Check a long Talk line and a quest title,
then repeat with the shipped `NotoSansCJKsc-Regular.otf` selected for the
families used by those nodes. Compare line breaks and game icons, disable
translation while the dialogue is open, and check that the original returns.
Use `/egloaddonprobe Talk` and `/egloaddonprobe Journal` to confirm the node
families if needed. Compare page counts and apply times in `NativeFontReplacement`.

The installed global client's Axis 12, 14, and 18 FDTs lack `请`, `认`, `奖`,
and `续`. The Simplified Chinese repertoire includes them. Seeing any of
these characters render in Axis with automatic fallback tests coverage the
stock font does not provide. Client validation is pending.

### Abugida and Georgian client checks

Native, swap, and overlay modes can be selected for Bengali, Devanagari,
Gujarati, Gurmukhi, Javanese, Kannada, Khmer, Lao, Malayalam, Myanmar, Odia,
Sinhala, Tamil, Telugu, Thai, and Tibetan language profiles. Bodo uses the
Devanagari face. Georgian, Tigrinya, and the Canadian Aboriginal syllabics
profiles can use their existing dedicated native fallbacks. The Sindhi
entries share the script-unspecified `sd` locale and stay overlay-only.

The native fallback builds glyphs for the configured script's Unicode ranges.
Native replacement preserves combining marks in these languages even when
the optional diacritics fallback is enabled for an eligible language.
Contextual shaping and cluster-aware wrapping for arbitrary text remain open
for scripts that need them. Use native mode or swap on a long Talk line and a
Journal title to check vowel placement, conjuncts, stacking, line breaks, and
game icons. Disable translation with the Talk window open and check that the
original returns.

On 2026-12-10, the maintainer reported successful in-game tests across
several languages using the Windows Debug build from `a8538cb`.

### Hindi Talk Debug probe

Use a Debug build, select Hindi, and turn off translation for Talk. Open an
NPC dialogue and run `/egloaddonprobe hindi-font on`. The probe displays a
fixed Devanagari sample in the native Axis body. Check that `कृपया` appears
intact, the vowel in `किताब` sits to the left, and `शिक्षक` and `प्रश्न`
show their conjuncts. Check the two lines and the game icon at the end.
With the same dialogue open, run `/egloaddonprobe hindi-font off` and compare
the original text and line breaks before and after two cycles. Advancing
the dialogue also ends the probe.

DirectWrite analyzes each sample word, applies glyph substitutions and
placements with the existing Noto Sans Devanagari face, and rasterizes the
positioned glyphs into the diagnostic atlas. The native layout hook consumes
the matching UTF-8 word at its original position. The probe suspends native
wrapping and auto-sizing for its authored lines, so the game receives each
word intact. The original dialogue is restored after releasing the font
override, with its original dimensions and wrapping flags. This probe
covers the fixed sample. Ordinary Hindi translation can also be tested through
the native font fallback in native and swap modes.
Offline preparation rasterized all seven sample words for each of the five
Axis sizes in the installed FDTs. Their masks fit on one 4096 x 4096 page
with the live Axis slot count from the earlier probe.

On 2026-12-10, the maintainer's screenshots from Debug build `a18fed2`
showed the fixed Hindi sample in two lines with composed Devanagari words and
the game icon. The original English already overflowed before activation.
Two probe cycles logged a captured and restored body of 110 x 299 px, each
with the same original visible payload on exit. The installed `ui/uld/Talk.uld`
defines body node 3 at 556 x 90 px and its background group (node 10, a
sibling of the body) at 544 x 144 px. These are template dimensions, separate
from the game client's live geometry.

The Talk handler now lets the game consume the original refresh values and
applies both cached and newly resolved translations through the same node
update. It keeps the chosen wrap width fixed and restores the captured payload
and presentation before the next game refresh, when leaving native mode, and
on hide or unload.

On 2026-12-10, the maintainer confirmed the Talk layout fix in game using the
Windows Debug build from `dd7f0b0`. To repeat the check on a fresh client, compare
a long original line before translation and after disable, then advance the
line and repeat with a cache hit and with the Hindi probe.

### Initial Korean Talk test

On 2026-12-09, the maintainer tested the Windows Debug build from `ed22599` in
the global client. They confirmed readable Hangul in the native Talk body,
correct wrapping on long lines, and restoration of the original dialogue when
the probe was turned off. The plugin log records five Axis sizes using two
texture pages, 1,301.5 ms of preparation, 3.7 ms to apply, and successful
disable after 231,622 fallback glyph lookups. This run validates the Talk
body with manual activation and disable.

Plugin font copies disable indexed secondary-font pairing. Native layout
uses a primary glyph's position in the game's glyph array to index the
secondary array. A glyph supplied from the plugin atlas lives in a separate
allocation. Keeping secondary pairing active caused an invalid read while
the game measured a Serbian Cyrillic tooltip on December 9, 2026.

Offline packing used the installed global client's FDT geometry
(2026.11.25.0000.0000) and assumed seven original texture slots per variant.
The Vietnamese repertoire fit on one 1024 x 1024 page per tested family.
The client still needs to confirm texture use, readability, and restoration.

### Custom font settings

The first configuration tab shows **Use custom fonts** below the target
language. Enable it to choose an installed Windows face or a TTF/OTF file for
each native game font family. Each target language keeps its own choices, and
**Use game font** clears a family's override. For an active override, Noto
supplies ordinary text glyphs missing from the chosen face. Korean uses
Noto Sans CJK KR for modern Hangul and the ordinary Latin and punctuation
repertoire. The game supplies private-use and special glyphs.

The replacements apply while an enabled translation surface uses native or
swap presentation. The plugin restores the native fonts when translation
stops or the active profile changes. Installed face names and file paths are
stored in the plugin configuration. A family whose source cannot be opened
uses the game font and reports a warning. When a page fills, the plugin
allocates another page of the same dimensions if the variant has a free
texture slot. If the family cannot fit within the native texture limit, it
keeps the game font and the warning identifies the variant and its page
budget.

Font selection keeps the current faces in use while DirectWrite rasterizes
the new glyphs and Dalamud uploads atlas pages asynchronously. The framework
thread captures native metrics and installs only the newest request. Changing
one family reuses the textures and font copies of the other active families.
The log records capture, preparation, and application times for each update.

### Debug client result

On December 8, 2026, the maintainer tested commit `c7ddc84` with Dalamud
`15.0.4.2`. At 21:59:36 local time, the runtime activated Noto Sans for five
Axis faces on one shared page. The client then translated the Gold Saucer
Attendant's tournament announcement in native `BattleTalk` mode. The
maintainer's screenshot shows the Vietnamese text in the native bubble with
visible diacritics. The matching text in the log is NFC. The Axis control
capture covered the installer and scene, so it lacks the matching bubble for
a side-by-side layout comparison.

The maintainer confirmed that the native game icons and private-use glyphs
looked correct with Noto Sans active. Noto Sans appeared slightly smaller
than Axis (roughly two pixels by eye) and remained legible. Both faces use
the same nominal size in this test. The apparent difference was not measured.

An earlier run logged 16,081,145 replacement glyph lookups and a completed
disable at 21:54:35. Visual restoration, Vietnamese NFD, and cleanup during
reload and unload still need a client check.

### Native font initialization failure

On 2026-12-12, Dalamud 15.0.4.3 reported two Reloaded allocation failures
while installing the GetGlyph hook. Both occurred before font preparation.
After restarting the game, seven Axis replacement profiles applied successfully.

Following an initialization failure, the latest requested profile can retry
after a 30-second delay. The game fonts stay in use during the delay. The
plugin shows one warning until a later initialization succeeds, and records
the details of each failed attempt in the log.

## Status

The official Dalamud and FFXIVClientStructs baseline now contains the native
font bindings required to start the feasibility spike.

GitHub issue: [#286](https://github.com/lokinmodar/Echoglossian/issues/286)

This document records the verified dependency baseline and the architectural
decision. It does not claim that native glyph fallback is implemented.

## Objective

Render missing LTR glyphs in native FFXIV UI text with fonts already bundled
by Echoglossian. Preserve the game's glyphs when they exist, and supply only
missing glyphs from the selected Echoglossian font.

The feature must remain opt-in and must not affect RTL, overlay-only, or
texture-backed presentation.

## Decision

Echoglossian will own the implementation.

- Do not require FFXIV-FontChanger or another plugin at runtime.
- Do not require IPC for the first implementation.
- Use only the FFXIVClientStructs assembly supplied by the supported Dalamud
  build.
- Do not package another FFXIVClientStructs assembly.
- Do not duplicate native signatures locally.
- Keep FFXIV-FontChanger as a technical reference, subject to its Apache-2.0
  license when code is reused.

IPC remains a possible future coordination mechanism. It is not part of the
minimum feature or its acceptance criteria.

## Verified official baseline

The dependency gate was rechecked on October 17, 2026.

- `Dalamud.dll`: `15.0.3.8`, commit
  `f7d06f363955251991222363a7c008b8998b6565`
- `FFXIVClientStructs.dll`: `7.57.0.9386`, commit
  `d6397a76b3a63c2b247025dc296653182b718ca6`
- FFXIVClientStructs pull request:
  [#2009](https://github.com/aers/FFXIVClientStructs/pull/2009)
- Pull request merge commit:
  `44b4a4d7a6fa74805976b55ab6cfd5e14c015b28`

The installed FFXIVClientStructs commit is a descendant of the merge commit
and is 36 commits ahead of it. Reflection against the official installed DLL
confirmed these members:

- `AtkFontManager.BuildFont`
- `AtkFontManager.GameFontTable`
- `AtkFontManager.LobbyFontTableStandardResolution`
- `AtkFontManager.LobbyFontTableHighResolution`
- `AtkFontManager.FontSet.PickFont`
- `AtkFontManager.FontSet.GetGlyph`
- `AtkTextNode.BuildFontCache`
- `AtkTextNode.FreeFontCache`
- `AtkFontAnalyzerBase.LayOutCharacter`
- `StdUnorderedMap<TKey, TValue>`

The generated `Addresses`, `Delegates`, and `MemberFunctionPointers` types are
also present for the relevant member functions.

## What the official DLL provides

FFXIVClientStructs now owns the mapped native structures, signatures, resolved
addresses, delegates, and generated wrappers. This removes the need for
Echoglossian to maintain local byte signatures for the spike.

The official DLL does not implement the font replacement behavior. The spike
must still provide:

- Dalamud hooks and their lifecycle;
- a private DirectWrite collection for bundled TTF or OTF files;
- missing-glyph detection and fallback-only selection;
- glyph shaping, rasterization, and atlas allocation;
- texture uploads outside repeated per-frame rebuild paths;
- native font-cache invalidation;
- deterministic hook, texture, COM, and unmanaged-memory disposal.

## Runtime boundaries

The service may run only when all of these conditions are true:

- the user explicitly enables the experimental feature;
- the selected target language is LTR;
- the presentation mode writes translated text into native UI;
- the selected font asset resolves successfully;
- every required FFXIVClientStructs address resolves.

Overlay-only and texture-backed modes must not initialize or call this
service. RTL behavior remains unchanged.

Any initialization failure must disable only native glyph fallback, log one
actionable error through `PluginRuntimeLog`, and preserve the existing
translation behavior.

## Minimum implementation scope

The first spike should touch only these areas:

- one isolated native-font service under `NativeUI/`;
- existing language font metadata in `LanguageInfo` and
  `LanguagesDictionary`;
- existing asset resolution through `AssetsManager`;
- existing presentation eligibility through `LanguagePresentationPolicy`;
- one experimental config flag, localized UI text, and localized failure
  notification;
- pure eligibility and font-path tests;
- hosted startup, failure, and disposal tests where DalaMock can model them.

Do not add an editor, presets, FreeType, custom line breaking, subpixel
rendering, nameplate support, or per-addon font configuration to the spike.

## Relationship to issue 217

Issue [#217](https://github.com/lokinmodar/Echoglossian/issues/217) removes
diacritics from eligible native replacement text because the game font lacks
some glyphs. Issue #286 aims to preserve the original Unicode text by adding
the missing glyphs instead.

Keep the #217 fallback unchanged until #286 passes runtime validation. After
that validation, reevaluate whether diacritic removal is still needed for LTR
native and swap modes. Do not remove the existing fallback as part of the
feasibility spike.

## Validation boundary

Unit tests can prove eligibility, configuration defaults, asset resolution,
and failure behavior. Hosted tests can prove startup and disposal wiring only
when the mock drives those paths.

DalaMock cannot prove native detours, FFXIV font-cache behavior, game texture
uploads, or rendered glyph output. Validate those behaviors in-game with the
Polish and Turkish samples listed in issue #286, including plugin reload and
unload.

## References

- [Dalamud IPC API](https://dalamud.dev/api/Dalamud.Plugin.Ipc/)
- [FFXIVClientStructs PR #2009](https://github.com/aers/FFXIVClientStructs/pull/2009)
- [FFXIV-FontChanger reference implementation](https://github.com/Soreepeong/FFXIV-FontChanger/tree/cbfe4ae71af1b42c66b7cd325031ff21316c56e9/FontChanger.DalamudPlugin)

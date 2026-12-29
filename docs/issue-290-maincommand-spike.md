# Issue 290 | Local Gubal packages for MainCommand

The first integration reads user-supplied Gubal files for English
`MainCommand` and `MainCommandCategory` rows. The
[configuration guide](../Echoglossian.Docs/src/content/docs/users/configuration.mdx)
describes installation and gap filling. The JSONL experiment below remains
private to the tests. This change publishes no package schema or translations.

## What transfers from Gubal

[Eorzea Localized](https://eorzealocalized.com/) links community language
projects. The [Gubal README](https://github.com/ashdam/gubal-library#readme)
describes local folders, translated resources, compatibility after game updates
and restarts. The separate [Brazilian Portuguese project](https://github.com/ashdam/ffxiv-language-pack-pt-br/blob/eb5e35cff5cc20d9e6d022d97441a417a31af741/pack.json)
has its own authorship and distribution metadata.

At that revision the [MainCommand corpus](https://github.com/ashdam/ffxiv-language-pack-pt-br/blob/eb5e35cff5cc20d9e6d022d97441a417a31af741/corpus/flat/MainCommand.json)
has 198 field entries for 99 row IDs. For example, MainCommand#3.5 and
MainCommand#3.6 have separate identities and 16-character hashes. The longest
target in this sample measures 388 UTF-16 code units.

Echoglossian uses a row identity. In NativeUI/Helpers/ReferenceTextPrefetchRuntime.cs,
ComputeMainCommandSourceContentHash covers schema version, ReferenceId, IconId,
CategoryId, MainCommandCategoryId, Unknown0, SortId, name and description, in that
order. This produces 64 uppercase hex characters. The generic reference payload
hash covers different fields. A field hash cannot establish that the current
row matches.

## Local Gubal inputs

**Custom Localization Package** accepts a local release ZIP or the root of a
local corpus checkout. No catalog, download, automatic update or game file
replacement is involved. Choose one installation per target language. The
reference-text lookup uses the validated field, a reusable saved translation,
then the selected engine only when **Fill gaps with another engine** is on.
Otherwise the original stays visible. The fallback setting applies across
enabled surfaces. Switching it off prevents new provider submissions. Requests
already inside an engine can finish, including its internal retries.

The importer requires the installed game version and the selected target.
A mismatch reports both game versions and keeps the last valid installation.

| Input | Checks before installation |
| --- | --- |
| Release ZIP | Read `gubal-manifest.json` and `gubal-compatibility.json`. Compare the four original EXH/EXD SHA-256 values with local Lumina data. Decode only `exd/maincommand_0_en.exd` and `exd/maincommandcategory_0_en.exd`. |
| JSON directory | Read `pack.json`, `coverage.json` and the two matching sheets in `corpus/flat`. Verify the game version in all three versioned files. Check field ID and hash syntax. The Gubal field hash algorithm is unverified, so a matching version cannot establish the original content of a JSON field. |

The selected local files must be regular files without linked ancestors.
The installer reads fixed paths, rejects duplicate keys and unsafe ZIP paths,
and never extracts an archive. Each selected file is limited to 1 MiB except
for the compatibility file (6 MiB) and coverage file (8 MiB). Each JSON sheet
allows up to 512 entries and 16 nesting levels. The two English EXDF v2
layouts have 16 and 8 fixed bytes per row respectively. Fields with no
corresponding local row or unsupported expressions count as skipped.

Both formats bind to the game's canonical source hash at import. At activation
the plugin checks the local row and expression shape again. These checks
establish compatibility with the supported sheets. They do not authenticate
the author or verify translation quality.

The local ID combines the Gubal name and normalized target. A release uses
its translation version. A checkout uses a digest of the two selected sheets.
Install and update use one transaction in `LocalizationPackages.sqlite` under
the plugin configuration directory. The existing translation schema and rows
stay intact. The worker prepares the snapshot before commit. A Framework
tick publishes both sheets together. Reinstalling the same ID and revision
keeps the saved rows. The original files can be moved after installation.
Deactivation keeps the installation. Confirmed removal deletes its own rows.

## Preserving formatted strings

The same validator checks EXD bytes and the JSON macro notation. It bounds
structured input to 1,024 bytes, checks lossless encoding and accepts balanced
display styles. Dynamic selectors, constants, nested branches and order must
agree with the original Lumina field. The translated branch text can change.
Links, sound and arbitrary sheet reads are rejected. Provider output is
always treated as text. A missing evaluator never exposes the macro notation.

The implementation follows these reference patterns.

- [Lumina](https://github.com/NotAdam/Lumina/blob/3c3ef0be5c7cd5a2aaf2cc7c67fdd2cc5605ac28/src/Lumina/Text/SeStringBuilder.cs#L97-L120) supplies a NUL-terminated view until the builder changes or returns to its pool. [FFXIVClientStructs](https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Component/GUI/AtkValue.cs#L72-L87) documents the copy made by `SetManagedString`.
- [AllaganTools](https://github.com/Critical-Impact/InventoryTools/blob/ad1ff01fede1848dfcd05b76a9ae13b0760d1222/InventoryTools/Tooltips/HeaderTextTooltip.cs#L82-L95) appends tooltip payloads. [CriticalCommonLib](https://github.com/Critical-Impact/CriticalCommonLib/blob/420f6880b16497a6d6356f6dbeda963364e4d5ef/Services/TooltipService.cs#L74-L81) writes the terminated bytes to its string array.
- [SimpleTweaks](https://github.com/Caraxi/SimpleTweaksPlugin/blob/d6a27f1acf7eb0da4a89459fe23960a9ded769fb/Tweaks/UiAdjustment/ExpPercentage.cs#L82-L119) encodes the final payload list. [VanillaPlus](https://github.com/MidoriKami/VanillaPlus/blob/532f64ed9013021cf898b8e2317ae8291ea9d1c7/VanillaPlus/Features/BetterSelectString/BetterSelectString.cs#L38-L55) and [KamiToolKit](https://github.com/MidoriKami/KamiToolKit/blob/5876828f138c6a858a844e1a626d3745bbadeab8/UI/Nodes/TextNode.cs#L132-L143) supply a builder view directly to the native setter.

For `_MainCommand`, ATK indices 3 through 9 map to category IDs 1 through 7.
Native and swap writes use the validated bytes in the live and refresh
buffers. Restoration requires the same addon and exact bytes still owned by
the handler. Overlay-only never claims a native slot. Swap keeps the original
on hover. Command details follow the existing overlay-only `ActionDetail`
policy. The shared ImGui renderer receives the validated SeString. Backends
that require plain text, including RTL textures, use its readable text.

## Inspect plain fields without installing

To inspect either input today, use PowerShell running on .NET 10 or newer.
Supply either argument alone for counts, or both to compare fields. Select the
directory containing corpus, not the flat subdirectory.

~~~powershell
./scripts/inspect-gubal-maincommand.ps1 -ReleasePath C:\packs\pack.zip -CorpusRoot C:\packs\source
~~~

The diagnostic reads only exd/maincommand_0_en.exd from the ZIP and
corpus/flat/MainCommand.json from the checkout. It does not extract files,
open game data, write to SQLite or print translations. IdenticalFields counts
ordinal matches by row ID and field. A blank value means no comparison ran.
This is a format probe. It does not validate the entire package or establish
that a translation is safe to apply.

The [PT-BR release](https://github.com/ashdam/ffxiv-language-pack-pt-br/releases/tag/2026.11.25.0000.0000_2026.12.24.0048)
contained 10705 ZIP members in 632863948 bytes. Its manifest reports
12212449380 installed bytes. The probe caps the archive at 768 MiB, its
central directory at 2 MiB and 16384 members, and each selected input at
1 MiB. It supports the observed single-disk ZIP layout without comments,
EXDF v2 with 16 fixed bytes per row, at most 256 rows and columns 5 and 6.
Other layouts need separate verification.

We read the release index and selected page by byte range. Repacking just
that page in memory and comparing with the [matching corpus revision](https://github.com/ashdam/ffxiv-language-pack-pt-br/blob/f37bb53bd52ad75000157794d5578fb6d6948ea8/corpus/flat/MainCommand.json)
yielded 194 identical plain fields out of 198. Four fields contained game
control bytes and were skipped. Repeating with the original central directory
and page at their original offsets in a zero-filled memory stream gave the same
194 matches. Unrelated resources were never fetched. No complete ZIP was installed or
tested end to end. The mapping is specific to this sample.

The plugin additionally checks the source files described in
[Gubal's resource checks](https://github.com/ashdam/gubal-library/blob/main/src/Gubal.Core/PackResourceCompatibility.cs)
and supports the four structured fields skipped by the plain-text probe.

## Reproduce the isolated tests

From the repository root with restored test dependencies, run

~~~powershell
dotnet build Echoglossian.Tests/Echoglossian.Tests.csproj -c Debug --no-restore -m:1
dotnet test Echoglossian.Tests/Echoglossian.Tests.csproj -c Debug --no-build -m:1 --filter "FullyQualifiedName~Package|FullyQualifiedName~Gubal" --logger "console;verbosity=detailed"
dotnet build Echoglossian.Mock.Tests/Echoglossian.Mock.Tests.csproj -c Debug --no-restore -m:1
dotnet test Echoglossian.Mock.Tests/Echoglossian.Mock.Tests.csproj -c Debug --no-build -m:1 -p:VSTestMaxCpuCount=1 --filter "FullyQualifiedName~LocalPackage|FullyQualifiedName~PackageCategory"
~~~

The separate JSONL experiment generates a private version-zero English to Brazilian Portuguese sample
in memory. Only translated names are modeled. It uses the metadata-sensitive
fixture from MainCommandTextPersistenceTests. The caller supplies the current
source hashes. Unknown or mismatched IDs count as stale. A repeated ID rejects
the whole sample, including repeats across files or with another hash.

The separate version-zero reader accepts a seekable stream up to 64 KiB, a manifest up to 4 KiB and
one to four flat JSONL parts up to 256 KiB each. Expanded data is therefore
bounded by 1 MiB plus the manifest. It caps lines at 4096 bytes before parsing,
JSON depth at four and total rows at 256. These experimental budgets leave room
above the observed 99 rows and short synthetic names. They do not establish
safe production limits. The reader uses the platform ZIP index, never extracts
files, and returns matches only after validating the final record. It does not
authenticate authors or certify the archive for redistribution.

## Measurements and test coverage

One Windows x64 Debug run with .NET SDK 10.0.400 at 2eaad833 used a 4705-byte
ZIP of 99 synthetic names. Validation took 0.70 ms. Validation plus one
transaction took 8.59 ms. The private in-memory SQLite database occupied
20480 bytes by page count. A warmed primary-key and hash query averaged
1.64 microseconds over 1000 repetitions of one hit. The timer excludes fixture
creation, database creation and table setup. There are no timing assertions.

At `9a623af1`, a local DalaMock check used FFXIV `2026.11.25.0000.0000`,
the PT-BR release index with all four required ZIP members at their original
offsets, and the four corresponding JSON files. The remaining ZIP bytes were
zero-filled. Both inputs produced identical rows for 99 commands and seven
categories, 205 accepted fields, zero skipped and a 45,056-byte SQLite file.
The four dynamic fields on commands 19, 49 and 60 evaluated after both
imports and after restart using simulated global parameters.

On that Windows x64 Debug run, the first ZIP operation including Framework
capture took 156 ms. The following JSON update took 43 ms. Ten thousand
in-memory identity and hash lookups averaged 0.72 and 0.64 microseconds
respectively. These single-run observations include warmup and machine load.
They do not measure frame times in the game.

| Requirement | Evidence |
| --- | --- |
| Source compatibility | `ReadAsync_MismatchedVersion_ReportsRequiredAndInstalled` and `ReadAsync_ForeignSourceOrTarget_RejectsRelease` |
| Only uncovered fields reach the provider and local DB | `PackageCoverage_OnlyMissingFieldsReachProviderAndLocalDatabase` |
| Switching offline prevents dispatch | `PackageMode_DisabledDuringPreparation_BlocksSyncAsyncAndBatchDispatch` |
| Transaction rollback | `InstallAsync_CancellationDuringInsert_RollsBackReplacement` and `Commit_UnreadableSibling_RollsBackRemovalAndReplacement` |
| Activation, update, corrupt ZIP, restart and removal | `LocalPackage_FrameworkActivation_RestoresCommandAndCategoryFromSidecar` |
| Dynamic text and style | `LocalPackage_GlobalNumber_SelectsOnlyTheMatchingStyledBranch` and `LocalPackage_PlatformExpression_ResolvesOnFrameworkAndPreservesStyleBytes` |
| Repaints and restoration | `PackageCategory_LiveAndRefreshBuffers_PreserveOnlyOwnedSeStrings` uses simulated ATK setters and two buffers over 1,000 repeated calls |

In game, verify picker and popup behavior, native category redraws, hover
labels in overlay-only and swap, command tooltip wrapping, and the effects of
disabling or replacing a pack while a menu is open. The mock checks data
and setter calls. It cannot establish final visual layout or real game state.

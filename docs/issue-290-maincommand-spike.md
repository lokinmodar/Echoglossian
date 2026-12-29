# Issue 290 | MainCommand package experiment

This is a test fixture for block 1. It defines no public file format. The plugin
does not read packages. No migration, installation, activation, translation
precedence, UI or runtime cache behavior changes here.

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

The requested **Custom Localization Package** control should accept a local
release ZIP or the root of a local corpus checkout. The user supplies the data.
Echoglossian will not distribute it or fetch updates. The control belongs with
translation settings. Keep the fallback engine selection available. ITranslator
only sees text and languages, so a package lookup needs the family's row identity
before the existing translation service call. A missing or stale field must keep
the current fallback available. Precedence over local edits is still open.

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

Before activation, verify the selected language and source. The release
compatibility metadata binds source resources to SHA-256 values, as shown in
[Gubal's resource checks](https://github.com/ashdam/gubal-library/blob/main/src/Gubal.Core/PackResourceCompatibility.cs).
The corpus uses different field hashes. Their source serialization has not
been established. Neither input can supply a trusted current row hash by
itself. Preserve structured strings until a tested mapping exists.
## Reproduce the isolated tests

From the repository root with restored test dependencies, run

~~~powershell
dotnet build Echoglossian.Tests/Echoglossian.Tests.csproj -c Debug --no-restore -m:1
dotnet test Echoglossian.Tests/Echoglossian.Tests.csproj -c Debug --no-build -m:1 --filter "FullyQualifiedName~MainCommandPackageSpikeTests|FullyQualifiedName~GubalMainCommandProbeTests" --logger "console;verbosity=detailed"
~~~

The test generates a private version-zero English to Brazilian Portuguese sample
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

## Measurements and remaining decisions

One Windows x64 Debug run with .NET SDK 10.0.400 at 2eaad833 used a 4705-byte
ZIP of 99 synthetic names. Validation took 0.70 ms. Validation plus one
transaction took 8.59 ms. The private in-memory SQLite database occupied
20480 bytes by page count. A warmed primary-key and hash query averaged
1.64 microseconds over 1000 repetitions of one hit. The timer excludes fixture
creation, database creation and table setup. There are no timing assertions.

Repeat with longer multilingual descriptions, missing keys, a larger authorized
corpus, disk I/O, provenance and peak memory measurements before choosing
production budgets. Confirm precedence with DB Manager users and decide how
partial rows should work before publishing a schema or author example. Any
future installer still needs transactional replacement, cancellation, rollback,
removal and restart tests. Live presentation and engine fallback remain untested.

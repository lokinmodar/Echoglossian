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
row matches. A future adapter would need a verified field mapping, original
source and metadata, rules for incomplete rows and permission to use the corpus.
We found no explicit redistribution license in the PT-BR pack metadata or
repository root. The library license alone does not resolve that question.
Keep interoperability conceptual until those checks are complete.

## Reproduce locally

From the repository root with restored test dependencies, run

~~~powershell
dotnet build Echoglossian.Tests/Echoglossian.Tests.csproj -c Debug --no-restore -m:1
dotnet test Echoglossian.Tests/Echoglossian.Tests.csproj -c Debug --no-build -m:1 --filter FullyQualifiedName~MainCommandPackageSpikeTests --logger "console;verbosity=detailed"
~~~

The test generates a private version-zero English to Brazilian Portuguese sample
in memory. Only translated names are modeled. It uses the metadata-sensitive
fixture from MainCommandTextPersistenceTests. The caller supplies the current
source hashes. Unknown or mismatched IDs count as stale. A repeated ID rejects
the whole sample, including repeats across files or with another hash.

The reader accepts a seekable stream up to 64 KiB, a manifest up to 4 KiB and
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

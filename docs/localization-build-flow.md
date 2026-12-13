# Localization build and Crowdin workflow

## Where changes belong

| Change | Where to make it |
| --- | --- |
| Add or edit English plugin UI text | `Properties/Resources.resx` on GitHub |
| Translate a current key or fix an existing translation | Crowdin editor, followed by proofreading approval |
| Publish approved translations to the plugin | Crowdin export and a reviewed PR to `v4-series` |
| Recover an older translation | Find the exact text in Git, an XLF, or Crowdin history, then review it against the current source in Crowdin |

Crowdin stores translation variants and approvals. GitHub holds the English
source and the approved snapshot shipped by the plugin. Approval takes effect
in the next export. Players receive that snapshot once it is merged and a
release is published. The files in `MultilingualResources/` are historical
translation assets. The normal build uses the RESX files.

## Routine synchronization

1. Merge English wording changes to `v4-series`. Sync the GitHub source in
   Crowdin. In the editor, check the key and full current English text before
   approving any variant.
2. Translate and approve in Crowdin. Keep composite-format parameters such as
   `{0}` and `{1:0.0}` intact. If a key still needs proofreading, leave its
   approval pending and let the plugin display the English resource.
3. Export approved strings through the
   [Crowdin GitHub integration](https://crowdin.com/project/echoglossian/integrations).
   Review the generated PR against the current `v4-series`. A normal export
   updates the locale-specific RESX files. Each file contains only its approved
   translations, so counts differ by locale and can be small.
4. Run `./scripts/test-resx-integrity.ps1` or check **Validate RESX integrity**
   in the PR. The check catches unknown or neutral locales, missing locale
   files, duplicate locale content, suspicious copies of English, bulk growth,
   unknown keys, and broken composite formats. It allows placeholder
   reordering and checks the indices, format specifiers, and repeated arguments.
5. If the gate flags bulk growth, confirm the count of current, approved,
   compatible strings for that locale in Crowdin. Review the new entries and
   record the confirmed count in `scripts/resx-locales.json`. The gate allows
   small changes above the last verified count (up to ten entries or ten
   percent, whichever is larger). The count is a reviewed baseline for CI,
   which runs without a Crowdin credential. It does not certify each approval.
6. Merge after review and CI pass. Release separately under the
   [repository release authorization rules](../AGENTS.md#release-authorization).

## Recover a translation that exists only in Git

1. Find the current English key in `Properties/Resources.resx` and the
   translated text in the previous RESX, the relevant XLF, or Git history.
   Compare the old source with the current wording and check the placeholders.
2. Find the current key and target language in Crowdin. Look at **all**
   translation variants first. If the exact translation is already there,
   reuse it. If it is missing, add that one reviewed text as a variant.
3. Approve the reviewed variant, then verify the value in an approved-only
   export. Repeat this for each verified Git-only entry. Keep the historical
   files and alternatives available for rollback or proofreading.
4. If an approved text fails CI, correct and review the variant in Crowdin.
   The plugin can use English for that key while a corrected variant is
   pending. Re-export after approval.

For issue #283, the source matched all 565 text values in the Crowdin branch
after decoding RESX entities. Seven pt-BR values already shipped in Git were
added and approved individually in Crowdin (translation IDs 31043 through
31055, odd numbers). Export 1 provided 2,010 valid translations across 12
locales. The remaining approved Basque value for
`CopiedNRecordsToClipboard` is missing its `{0}` argument and needs a corrected
variant. Its existing text remains available in Crowdin and in the historical
XLF. [Issue #283](https://github.com/lokinmodar/Echoglossian/issues/283)

## Integration settings

- Track the `v4-series` source branch using `crowdin.yml`. The only source
  entry is `Properties/Resources.resx` and the path for translated outputs is
  `Properties/Resources.%locale%.resx`. The `%locale%` expansion keeps
  `pt-BR` and `pt-PT` distinct.
- Enable **Skip untranslated strings** and **Export only approved translations**.
  The project API exposes these as `skipUntranslatedStrings` /
  `exportTranslatedOnly` and `exportApprovedOnly`.
- In the integration settings, leave **Always import new translations from
  the repository** off. Use **One-time translation import** only when
  bootstrapping from a vetted snapshot. Routine source sync uploads the
  English file. Routine translation sync exports approved values into GitHub.
- The source file mapping excludes Crowdin target `en`. The English root
  handles all English lookups and missing fields without an `en-US` satellite.
  Excluding the file target preserves existing Crowdin project history.
- [PR #253](https://github.com/lokinmodar/Echoglossian/pull/253) is an old
  recovery snapshot. Use it as evidence when reviewing historical text.
  After the repair merges and the Basque variant is fixed, verify the import
  toggle, sync the current source branch, and generate a fresh Crowdin PR.

## How the plugin selects the language

The plugin reads the first preferred Windows display language at startup
using [GetUserPreferredUILanguages](https://learn.microsoft.com/en-us/windows/win32/api/winnls/nf-winnls-getuserpreferreduilanguages).
It tries the published locale first. Deliberate neutral aliases include
`fr` to `fr-FR` and `pt` to `pt-PT`. An unsupported locale uses the
English root. A supported locale can still fall back to English for an
individual missing key. Restart the plugin after changing the Windows display
language.

`DefaultPluginCulture` stores `auto` for automatic selection. The former
default `en`, a missing value, and a blank value all become `auto`.
Other explicit values remain overrides. Use `en-US` to explicitly request
English in the JSON configuration. The plugin assigns only
`Resources.Culture`. The FFXIV client language and translator target are
independent.

## Adding a locale

Update `PluginCultureLocaleHelper`, `scripts/resx-locales.json`, and the
docs-site locale map when adding or renaming a published locale. Add a test
that reads a translated key directly from the new satellite.

```powershell
node ./Echoglossian.Docs/scripts/check-locales.mjs
```

If you also edit the translation-surface catalog, validate it with
`./scripts/update-translation-surface-docs.ps1 -ValidateOnly`. Run the same
script without the switch to regenerate its support matrices and the
[translation-surface runtime map](translation-surface-runtime-map.md).

## Build verification

The .NET SDK generates the resource accessor and builds the satellite
assemblies. Visual Studio Multilingual App Toolkit (MAT) is optional.
To enable the existing Visual Studio integration locally, use
`-p:EnableVisualStudioMatTargets=true`.

```powershell
dotnet build Echoglossian.slnx -c Debug --no-restore
dotnet test Echoglossian.Tests/Echoglossian.Tests.csproj -c Debug --no-build
dotnet build Echoglossian.Mock.Tests/Echoglossian.Mock.Tests.csproj -c Debug --no-restore
dotnet test Echoglossian.Mock.Tests/Echoglossian.Mock.Tests.csproj -c Debug --no-build -p:VSTestMaxCpuCount=1
./scripts/test-plogon-like-build.ps1
```

The Plogon-like script defaults to the .NET 10 Docker image and uses
`DalamudLibPath` and `IsPlogonBuild=True`. When the Docker daemon is
unavailable, run it with `-UseLocalBuild` and check that the output
contains `<locale>/Echoglossian.resources.dll` for every locale in
`scripts/resx-locales.json`. Keep the generated
`Properties/Resources.Designer.cs` in sync when changing the English
resource keys.

## In-game verification for issue #283

Use a test plugin configuration and restart Windows or sign out and back in
if Windows asks after changing its display language. Start FFXIV and load
the tested Echoglossian build. Keep the translator target and the FFXIV
client language fixed while testing these Windows locales.

| Windows display language | Expected `/eglo` configuration title |
| --- | --- |
| `pt-BR` | Configuração do Echoglossian |
| `pt-PT` | Configuração ecoglossiana |
| `fr-FR` | Configuration échoglossienne |
| `ja-JP` | Echoglossian Configuration |

For each locale, open `/eglo` and check the title and command help. Trigger
a plugin-owned notification and check its labels against the same locale.
In a Debug build, `/egloquestprobe` help exercises English fallback for a
key absent from those satellites. Repeat one supported case with an old
`"DefaultPluginCulture": "en"` config, then test an explicit `"en-US"`
override. Confirm that the configured translation target stays fixed.

## Upstream

This folder vendors the minimum DalaMock source needed by `Echoglossian.Mock` and
`Echoglossian.Mock.Tests`.

- Upstream repository: https://github.com/Critical-Impact/DalaMock
- Upstream tag: `6.2.0`
- Upstream commit: `1eb468494f9bc5f123b54a5c5d20c3fd182f8ca9`
- Upstream tag date: October 3, 2026

## Local Patch

This vendored copy currently carries two narrow compatibility fixes required by
the hosted preview and mock rails:

1. `DalaMock/Plugin/PluginLoader.cs`
   - hosted startup that uses an async adapter plus
     `PluginLoadSettings.AssemblyLocation` can resolve the wrong plugin assembly
     identity
   - the local patch prefers the explicit assembly location and avoids adapter
     base-type resolution that can collapse to `System.Private.CoreLib`
2. `DalaMock/Mocks/DalamudServices/MockSeStringEvaluator.cs`
   - `SwitchPlatform` avoids a blocking call to `Util.IsWine()` in headless
     sessions. Both desktop IDs already select row 2 in each group of 20.
   - `LocalPackage_PlatformExpression_ResolvesOnFrameworkAndPreservesStyleBytes`
     checks the evaluated bytes against the local Lumina platform row.
   - Numeric global parameters come from the managed values seeded on
     `MockMacroDecoder`. The headless host has no live `RaptureTextModule`.
     `LocalPackage_GlobalNumber_SelectsOnlyTheMatchingStyledBranch` exercises
     both branches of a command condition.

Upstream 6.2.0 supplies the `MockFramework.CreateDebouncer` implementation and
the corresponding `Debouncer` type, so this vendor copy retains no local
debouncer shim.

Apart from these fixes, vendored comments and documentation may have
punctuation normalized to comply with this repository's no-U+2014 policy.

## Upstream Intent

Both fixes are candidates for upstream hosted-plugin support. See
`docs/dalamock-hosted-preview-boundary.md` for the boundary between upstream
DalaMock fixes and Echoglossian-specific hosting code.

Revisit this folder when upstream releases a version that includes equivalent
fixes so the vendored copy can be reduced or removed.

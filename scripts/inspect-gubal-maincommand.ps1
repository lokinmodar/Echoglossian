# Copyright (c) lokinmodar. All rights reserved.
# Local read-only comparison for issue 290. Requires PowerShell on .NET 10 or later.
# Example: ./scripts/inspect-gubal-maincommand.ps1 -ReleasePath C:\packs\pack.zip -CorpusRoot C:\packs\source
[CmdletBinding()]
param(
    [string]$ReleasePath,
    [string]$CorpusRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([Environment]::Version.Major -lt 10 -or (!$ReleasePath -and !$CorpusRoot)) {
    throw 'Use PowerShell on .NET 10+ and supply -ReleasePath, -CorpusRoot or both.'
}

if (!('Echoglossian.LocalizationPackages.GubalMainCommandReader' -as [type])) {
    Add-Type -LiteralPath (Join-Path $PSScriptRoot '../LocalizationPackages/GubalMainCommandReader.cs')
}

# The caller selects local files. No paths or URLs from the package are followed.
function Open-LocalPackageInput([string]$Path) {
    $full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    if ([Uri]::new($full).IsUnc -or [IO.DriveInfo]::new([IO.Path]::GetPathRoot($full)).DriveType -eq 'Network') {
        throw 'Select a local file.'
    }

    $item = [IO.FileInfo]::new($full)
    while ($null -ne $item) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Linked inputs are unsupported.'
        }

        $item = if ($item -is [IO.FileInfo]) { $item.Directory } else { $item.Parent }
    }

    return [IO.File]::OpenRead($full)
}

$release = $null
$corpus = $null
$matches = $null
if ($ReleasePath) {
    $stream = Open-LocalPackageInput $ReleasePath
    try {
        $release = [Echoglossian.LocalizationPackages.GubalMainCommandReader]::ReadRelease($stream)
    }
    finally {
        $stream.Dispose()
    }
}

if ($CorpusRoot) {
    $stream = Open-LocalPackageInput ([IO.Path]::Combine($CorpusRoot, 'corpus', 'flat', 'MainCommand.json'))
    try {
        $corpus = [Echoglossian.LocalizationPackages.GubalMainCommandReader]::ReadCorpus($stream)
    }
    finally {
        $stream.Dispose()
    }
}

if ($null -ne $release -and $null -ne $corpus) {
    $matches = 0
    foreach ($key in $release.Keys) {
        if ($corpus.ContainsKey($key) -and [string]::Equals($release[$key], $corpus[$key], [StringComparison]::Ordinal)) {
            $matches++
        }
    }
}

[pscustomobject]@{
    ReleasePlainFields = if ($null -ne $release) { $release.Count }
    CorpusFields = if ($null -ne $corpus) { $corpus.Count }
    IdenticalFields = $matches
}

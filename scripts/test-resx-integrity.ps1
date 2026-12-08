#requires -Version 7.4
# Validate the RESX files used by the runtime. Expected locales and the
# reviewed Crowdin approval counts live in resx-locales.json.

[CmdletBinding()]
param(
    [string]$RepositoryRoot = (Split-Path -Parent $PSScriptRoot)
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Read-ResxData([string]$Path)
{
    $document = [System.Xml.Linq.XDocument]::Load($Path, [System.Xml.Linq.LoadOptions]::PreserveWhitespace)
    if ($document.Root.Name -cne 'root')
    {
        throw "${Path}: expected a RESX root element."
    }

    $entries = [System.Collections.Generic.Dictionary[string, System.Xml.Linq.XElement]]::new(
        [StringComparer]::Ordinal)
    foreach ($element in $document.Root.Elements('data'))
    {
        $name = $element.Attribute('name')?.Value
        if ([string]::IsNullOrWhiteSpace($name) -or $null -eq $element.Element('value'))
        {
            throw "${Path}: each data entry needs a name and value element."
        }

        if (-not $entries.TryAdd($name, $element))
        {
            throw "${Path}: duplicate key '$name'."
        }
    }

    return $entries
}

function Test-StringEntry([System.Xml.Linq.XElement]$Entry)
{
    return $null -eq $Entry.Attribute('type') -and $null -eq $Entry.Attribute('mimetype')
}

function Get-FormatSignature([string]$Value)
{
    [void][System.Text.CompositeFormat]::Parse($Value)
    # Consume escaped braces before matching placeholders. Keep the argument
    # number, format specifier and repetition count, while allowing reordering.
    $tokens = [regex]::Matches($Value, '\{\{|\}\}|\{(?<index>[0-9]+) *(?:, *-?[0-9]+ *)?(?::(?<format>[^{}]*))?\}')
    $items = [System.Collections.Generic.List[string]]::new()
    foreach ($token in $tokens)
    {
        if ($token.Groups['index'].Success)
        {
            $items.Add("$([int]$token.Groups['index'].Value):$($token.Groups['format'].Value)")
        }
    }

    $items.Sort([StringComparer]::Ordinal)
    return ConvertTo-Json -Compress -InputObject ($items.ToArray())
}

function Test-SameText([string]$Left, [string]$Right)
{
    return [string]::Equals(
        [regex]::Replace($Left.Trim(), '\s+', ' '),
        [regex]::Replace($Right.Trim(), '\s+', ' '),
        [StringComparison]::OrdinalIgnoreCase)
}

$resourceDir = Join-Path $RepositoryRoot 'Properties'
$policyPath = Join-Path $RepositoryRoot 'scripts/resx-locales.json'
$locales = Get-Content -Raw -Encoding utf8 -LiteralPath $policyPath | ConvertFrom-Json -AsHashtable
$source = Read-ResxData (Join-Path $resourceDir 'Resources.resx')
$sourceFormats = [System.Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
$localizedSets = [System.Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
$problems = [System.Collections.Generic.List[string]]::new()

foreach ($key in $source.Keys)
{
    if (Test-StringEntry $source[$key])
    {
        try
        {
            $sourceFormats.Add($key, (Get-FormatSignature $source[$key].Element('value').Value))
        }
        catch
        {
            $problems.Add("Resources.resx/${key}: invalid composite format.")
        }
    }
}

foreach ($file in Get-ChildItem -LiteralPath $resourceDir -File -Filter 'Resources.*.resx')
{
    if ($file.Name -cnotmatch '^Resources\.(?<locale>[a-z]{2}-[A-Z]{2})\.resx$' -or
        -not ($locales.Keys -ccontains $Matches.locale))
    {
        $problems.Add("${file}: unexpected resource locale. English uses Resources.resx.")
        continue
    }

    $locale = $Matches.locale
    $local = Read-ResxData $file.FullName
    $strings = [System.Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
    $sourceCopies = 0

    foreach ($key in $local.Keys)
    {
        $entry = $local[$key]
        $value = $entry.Element('value').Value
        $sourceEntry = $null
        if (-not $source.TryGetValue($key, [ref]$sourceEntry))
        {
            $problems.Add("${locale}/${key}: key is absent from Resources.resx.")
            continue
        }

        $sourceValue = $sourceEntry.Element('value').Value
        if (-not (Test-StringEntry $entry) -or -not (Test-StringEntry $sourceEntry))
        {
            # Crowdin can carry through unchanged source-owned asset references.
            if ($value -cne $sourceValue -or
                $entry.Attribute('type')?.Value -cne $sourceEntry.Attribute('type')?.Value -or
                $entry.Attribute('mimetype')?.Value -cne $sourceEntry.Attribute('mimetype')?.Value)
            {
                $problems.Add("${locale}/${key}: localized non-string resource differs from the root.")
            }

            continue
        }

        $strings.Add($key, $value)
        if ([string]::IsNullOrWhiteSpace($value) -and -not [string]::IsNullOrWhiteSpace($sourceValue))
        {
            $problems.Add("${locale}/${key}: blank value shadows English fallback.")
        }

        if (Test-SameText $value $sourceValue)
        {
            $sourceCopies++
        }

        try
        {
            if ($sourceFormats.ContainsKey($key) -and (Get-FormatSignature $value) -cne $sourceFormats[$key])
            {
                $problems.Add("${locale}/${key}: composite format arguments differ from the root.")
            }
        }
        catch
        {
            $problems.Add("${locale}/${key}: invalid composite format.")
        }
    }

    $count = $strings.Count
    $approved = $locales[$locale].approved
    if ($count -eq 0)
    {
        $problems.Add("${locale}: file contains no translated strings.")
    }
    elseif ($count -ge 20 -and $sourceCopies -ge ($count * 0.85))
    {
        $problems.Add("${locale}: $sourceCopies of $count values copy the English source.")
    }

    $growthAllowance = [Math]::Max(10, [Math]::Ceiling($approved * 0.10))
    if ($count -gt ($approved + $growthAllowance))
    {
        $problems.Add("${locale}: $count strings exceed the confirmed approval count ($approved) by more than $growthAllowance.")
    }

    foreach ($other in $localizedSets.Keys)
    {
        $previous = $localizedSets[$other]
        if ($previous.Count -ne $count)
        {
            continue
        }

        $different = $false
        foreach ($key in $strings.Keys)
        {
            if (-not $previous.ContainsKey($key) -or $previous[$key] -cne $strings[$key])
            {
                $different = $true
                break
            }
        }

        if (-not $different)
        {
            $problems.Add("${locale} and ${other}: identical localized entries.")
        }
    }

    $localizedSets.Add($locale, $strings)
    Write-Host "${locale}: $count strings, $sourceCopies source-equivalent, $approved verified approvals."
}

foreach ($locale in $locales.Keys)
{
    if (-not $localizedSets.ContainsKey($locale))
    {
        $problems.Add("${locale}: missing published RESX file.")
    }
}

if ($problems.Count -gt 0)
{
    throw "RESX integrity check failed:`n$($problems -join "`n")"
}

Write-Host "RESX integrity check passed for $($localizedSets.Count) locales."

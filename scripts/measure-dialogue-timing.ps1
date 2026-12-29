#requires -Version 5.1
# Copyright (c) lokinmodar. All rights reserved.
# Summarize automatic Talk and BattleTalk captures without printing dialogue or provider details.
# Example: .\scripts\measure-dialogue-timing.ps1 -Last 10 | Format-Table -AutoSize
# Pass -Path to inspect a rotated file. Missing stages stay blank, including on older plugin builds.
[CmdletBinding()]
param(
    [string]$Path = (Join-Path $env:APPDATA 'XIVLauncher\pluginConfigs\Echoglossian\Echoglossian.log'),
    [ValidateRange(1, 10000)]
    [int]$Last = 20
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-DialogueInterval([hashtable]$Sample, [string]$Start, [string]$End)
{
    if ($Sample.ContainsKey($Start) -and $Sample.ContainsKey($End) -and $Sample[$End] -ge $Sample[$Start])
    {
        [Math]::Round($Sample[$End] - $Sample[$Start], 1)
    }
}

$pattern = '\[DialogueTiming\] addon=(Talk|_BattleTalk) request=([0-9]+) stage=([a-z-]+) captureToStageMs=([0-9]+(?:\.[0-9]+)?)(?=\s|$)'
$samples = [System.Collections.Generic.List[hashtable]]::new()
$active = @{}
Select-String -LiteralPath $Path -Encoding UTF8 -CaseSensitive -Pattern $pattern | ForEach-Object {
    $fields = $_.Matches[0].Groups
    $key = $fields[1].Value + '/' + $fields[2].Value
    $stage = $fields[3].Value
    # Request numbers can restart when the plugin reloads. Older builds emitted only presentation events.
    if (!$active.ContainsKey($key) -or $stage -eq 'lookup-start' -or $active[$key].ContainsKey($stage))
    {
        $active[$key] = @{ Addon = $fields[1].Value; Request = $fields[2].Value }
        $samples.Add($active[$key])
    }

    $active[$key][$stage] = [double]::Parse($fields[4].Value, [Globalization.CultureInfo]::InvariantCulture)
}

if ($samples.Count -eq 0)
{
    Write-Warning 'No dialogue timings found. Keep /eglotranslatordebugger open during automatic dialogue translation.'
}

# Select by capture order after grouping. A slow older capture can finish after a newer one.
foreach ($sample in ($samples | Select-Object -Last $Last))
{
    [pscustomobject]@{
        Addon = $sample.Addon
        Request = $sample.Request
        LookupMs = Get-DialogueInterval $sample 'lookup-start' 'lookup-complete'
        TranslationMs = Get-DialogueInterval $sample 'translation-start' 'translation-complete'
        PostDraftMs = Get-DialogueInterval $sample 'draft-ready' 'publish-queued'
        QueueMs = Get-DialogueInterval $sample 'publish-queued' 'published'
        PublishedMs = $sample['published']
        NativeMs = $sample['native-applied']
        OverlayMs = $sample['overlay-translation-drawn']
    }
}

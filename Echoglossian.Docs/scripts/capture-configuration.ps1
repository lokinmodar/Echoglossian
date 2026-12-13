# Regenerates the illustrated guide with a fresh example config in the standalone previewer.
# From the repository root: .\Echoglossian.Docs\scripts\capture-configuration.ps1
# To capture only the extra windows, pass -Page hud,database-editor,translator-debugger.
# Requires the repository's Windows previewer build prerequisites and FFmpeg on PATH.
[CmdletBinding()]
param(
    [ValidateSet('en', 'pt-BR')]
    [string[]] $Locale = @('en', 'pt-BR'),
    [string[]] $Page
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$assets = Join-Path $PSScriptRoot '../src/assets/configuration'
$project = Join-Path $repo 'Echoglossian.Previewer/Echoglossian.Previewer.csproj'
$ffmpeg = (Get-Command ffmpeg.exe -CommandType Application).Source
$pages = [ordered]@{
    setup = 174
    advanced = 792
    talk = 365
    'battle-talk' = 365
    'toast-general' = 615
    'toast-screen-info' = 615
    'toast-error' = 450
    'toast-class-job' = 450
    'toast-hint' = 450
    'toast-quest' = 615
    subtitles = 365
    'mini-talk' = 365
    journal = 600
    'quest-windows' = 480
    maps = 440
    'selection-dialogs' = 530
    'game-windows' = 700
    tooltips = 792
    nameplates = 520
    troubleshooting = 268
    about = 430
    hud = 610
    'database-editor' = 800
    'translator-debugger' = 365
}
if (!$Page) { $Page = $pages.Keys }
foreach ($key in $Page) {
    if (!$pages.Contains($key)) { throw "Unknown capture page: $key" }
}
$scratch = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) ('eglo-docs-' + [guid]::NewGuid()))

Push-Location $repo
try {
    dotnet build $project -c Debug -v quiet
    if ($LASTEXITCODE -ne 0) { throw "The previewer build failed ($LASTEXITCODE)." }

    # A blank SQLite source lets the editor display its table list without user records.
    $emptyDb = New-Item -ItemType File -Path (Join-Path $scratch.FullName 'empty.db')
    foreach ($culture in $Locale) {
        $output = New-Item -ItemType Directory -Force (Join-Path $assets $culture.ToLowerInvariant())
        foreach ($name in $Page) {
            $sample = @{
                Lang = 81 # Brazilian Portuguese target
                DefaultPluginCulture = if ($culture -eq 'en') { 'en-US' } else { $culture }
                ChosenTransEngineKey = 'Google'
                UseCustomFonts = $name -eq 'advanced'
                ShowTranslationToggleButton = $name -eq 'hud'
                Translate = $name -notin @('setup', 'advanced')
                TranslateTalk = $true
                TranslateBattleTalk = $true
                TranslateTalkSubtitle = $true
                TranslateMiniTalk = $true
                TranslateToast = $true
                TranslateWideTextToast = $true
                TranslateErrorToast = $true
                TranslateAreaToast = $true
                TranslateClassChangeToast = $true
                TranslateTextGimmickHint = $true
                TranslateQuestToast = $true
                TranslateJournal = $true
                TranslateTooltips = $true
                TranslateTooltipAddon = $true
                TranslateNamePlates = $true
            }
            $config = Join-Path $scratch.FullName 'example.json'
            $sample | ConvertTo-Json | Set-Content -LiteralPath $config -Encoding utf8
            $capture = Join-Path $scratch.FullName "$culture-$name"
            $target = switch ($name) {
                'database-editor' { 'db-manager-window' }
                'translator-debugger' { 'translator-metrics-window' }
                default { 'config-window' }
            }
            $database = if ($name -eq 'database-editor') { $emptyDb.FullName } else { Join-Path $scratch.FullName 'no-database.db' }
            $captureOptions = @(
                '--config', $config, '--db', $database, '--screenshot', 'full', '--capture-target', $target,
                '--plugin-window-backend', 'standalone',
                '--scenario', 'talk', '--viewport', '1920x1080', '--output', $capture
            )
            $top = 0
            if ($target -eq 'config-window') {
                $tab = if ($name -eq 'hud') { 'advanced' } else { $name }
                $captureOptions += @('--config-page', $tab)
                # Omit the version bar, or zoom in on General Settings for the HUD control.
                $top = if ($name -eq 'hud') { 476 } else { 20 }
            }

            dotnet run --project $project -c Debug --no-build -- @captureOptions
            if ($LASTEXITCODE -ne 0) { throw "Capture failed for $culture/$name ($LASTEXITCODE)." }

            $png = Join-Path $capture "full-talk-$($target.Replace('-', ''))-1920x1080.png"
            $webp = Join-Path $output.FullName "$name.webp"
            & $ffmpeg -hide_banner -loglevel error -y -i $png -vf "crop=iw:$($pages[$name] - $top):0:$top" -c:v libwebp -lossless 1 $webp
            if ($LASTEXITCODE -ne 0) { throw "WebP encoding failed for $culture/$name ($LASTEXITCODE)." }
        }
    }
}
finally {
    Pop-Location
    $resolvedScratch = (Resolve-Path -LiteralPath $scratch.FullName).Path
    if ($resolvedScratch -eq $scratch.FullName -and
        [IO.Path]::GetDirectoryName($resolvedScratch) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        $scratch.Name -like 'eglo-docs-*') {
        Remove-Item -LiteralPath $resolvedScratch -Recurse
    }
}

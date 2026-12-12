# Regenerates the illustrated guide with a fresh example config in the standalone previewer.
# From the repository root: .\Echoglossian.Docs\scripts\capture-configuration.ps1
# Requires the repository's Windows previewer build prerequisites and FFmpeg on PATH.
[CmdletBinding()]
param(
    [ValidateSet('en', 'pt-BR')]
    [string[]] $Locale = @('en', 'pt-BR')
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
}
$scratch = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) ('eglo-docs-' + [guid]::NewGuid()))

Push-Location $repo
try {
    dotnet build $project -c Debug -v quiet
    if ($LASTEXITCODE -ne 0) { throw "The previewer build failed ($LASTEXITCODE)." }

    foreach ($culture in $Locale) {
        $output = New-Item -ItemType Directory -Force (Join-Path $assets $culture.ToLowerInvariant())
        foreach ($page in $pages.Keys) {
            $sample = @{
                Lang = 81 # Brazilian Portuguese target
                DefaultPluginCulture = if ($culture -eq 'en') { 'en-US' } else { $culture }
                ChosenTransEngineKey = 'Google'
                UseCustomFonts = $page -eq 'advanced'
                Translate = $page -notin @('setup', 'advanced')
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
            $capture = Join-Path $scratch.FullName "$culture-$page"
            $captureOptions = @(
                '--config', $config, '--db', (Join-Path $scratch.FullName 'no-database.db'), '--screenshot', 'full', '--capture-target', 'config-window',
                '--plugin-window-backend', 'standalone', '--config-page', $page,
                '--scenario', 'talk', '--viewport', '1920x1080', '--output', $capture
            )

            dotnet run --project $project -c Debug --no-build -- @captureOptions
            if ($LASTEXITCODE -ne 0) { throw "Capture failed for $culture/$page ($LASTEXITCODE)." }

            $png = Join-Path $capture 'full-talk-configwindow-1920x1080.png'
            $webp = Join-Path $output.FullName "$page.webp"
            # Keep navigation and relevant controls, omitting the version title bar, blank space and recurring footer.
            & $ffmpeg -hide_banner -loglevel error -y -i $png -vf "crop=1000:$($pages[$page] - 20):0:20" -c:v libwebp -lossless 1 $webp
            if ($LASTEXITCODE -ne 0) { throw "WebP encoding failed for $culture/$page ($LASTEXITCODE)." }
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

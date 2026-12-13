# Copyright (C) 2026 lokinmodar
# SPDX-License-Identifier: AGPL-3.0-or-later

<#
.SYNOPSIS
Audits synchronous database operations in production runtime source.

.DESCRIPTION
Scans the production source tree for synchronous Entity Framework,
SQLite, persistence-helper, and blocking operation patterns. The current
findings must exactly match the checked-in baseline unless -UpdateBaseline is
used to deliberately refresh that baseline. CI uses -Enforce to reject all
prohibited findings even if a finding already appears in the baseline.

.EXAMPLE
.\scripts\audit-sync-db-hotpaths.ps1

.EXAMPLE
.\scripts\audit-sync-db-hotpaths.ps1 -UpdateBaseline `
    -ReportPath .\docs\issue-258-sync-db-hotpath-inventory.md
#>

[CmdletBinding()]
param(
    [string]$RepositoryRoot,
    [string]$BaselinePath,
    [string]$ReportPath,
    [switch]$UpdateBaseline,
    [switch]$Enforce
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($Enforce -and $UpdateBaseline) {
    throw 'The enforced audit cannot update its baseline.'
}

$scriptDirectory = Split-Path -Parent $PSCommandPath
if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) {
    $RepositoryRoot = (Resolve-Path (Join-Path $scriptDirectory '..')).Path
}

if ([string]::IsNullOrWhiteSpace($BaselinePath)) {
    $BaselinePath = Join-Path $scriptDirectory 'sync-db-hotpaths-baseline.json'
}

if ([string]::IsNullOrWhiteSpace($ReportPath)) {
    $ReportPath = Join-Path $scriptDirectory '..\artifacts\issue-258\sync-db-hotpath-audit.md'
}

function Get-MigrationStage {
    param(
        [Parameter(Mandatory)][string]$RelativePath,
        [string]$Category,
        [string]$Evidence)

    if ($Category -eq 'persistence-helper-call' -and
        $RelativePath -match '(^|/)DbFirstGameWindowAddonHandler(?:\.[^/]+)?\.cs$' -and
        $Evidence -match '^StringArrayDataPersistenceHelper\s*\.') {
        return 'DB-6'
    }

    switch -Regex ($RelativePath) {
        'ReferenceText|MainCommand' { return 'DB-2' }
        'StringArray' { return 'DB-6' }
        'Quest|ToDo|Journal|ScenarioTree|RecommendList|AreaMap' { return 'DB-3' }
        'Action|Item|Trait|Tooltip' { return 'DB-4' }
        'GameWindow' { return 'DB-5' }
        'DBManagerUI|Echoglossian\.cs' { return 'DB-8' }
        default { return 'DB-7' }
    }
}

function ConvertTo-NormalizedPath {
    param([Parameter(Mandatory)][string]$Path)

    return $Path.Replace('\', '/')
}

function ConvertTo-NormalizedEvidence {
    param([Parameter(Mandatory)][string]$Evidence)

    return [regex]::Replace($Evidence.Trim(), '\s+', ' ')
}

function ConvertTo-CodeOnlyContent {
    param(
        [Parameter(Mandatory)][AllowEmptyString()][string]$Content)

    if ([string]::IsNullOrEmpty($Content)) {
        return $Content
    }

    $nonCodePattern = [regex]::new(
        '(?s)/\*.*?\*/|//[^\r\n]*|' +
        '\$*"{3,}.*?"{3,}|' +
        '@"(?:""|[^"])*"|' +
        '"(?:\\.|[^"\\])*"|' +
        '''(?:\\.|[^''\\])*''')
    return $nonCodePattern.Replace(
        $Content,
        {
            param($match)
            return [regex]::Replace($match.Value, '[^\r\n]', ' ')
        })
}

function Test-ExcludedPath {
    param([Parameter(Mandatory)][string]$RelativePath)

    $paddedPath = "/$RelativePath/"
    foreach ($excludedSegment in @(
            '/bin/',
            '/obj/',
            '/.git/',
            '/.worktrees/',
            '/worktrees/',
            '/artifacts/',
            '/vendor/',
            '/scripts/',
            '/.superpowers/',
            '/Echoglossian.Tests/',
            '/Echoglossian.Mock/',
            '/Echoglossian.Mock.Tests/',
            '/Echoglossian.Previewer/',
            '/Echoglossian.Previewer.Tests/',
            '/Echoglossian.Docs/',
            '/EFCoreSqlite/Migrations/')) {
        if ($paddedPath.IndexOf(
                $excludedSegment,
                [StringComparison]::OrdinalIgnoreCase) -ge 0) {
            return $true
        }
    }

    return $false
}

function New-Finding {
    param(
        [Parameter(Mandatory)][string]$Category,
        [Parameter(Mandatory)][string]$RelativePath,
        [Parameter(Mandatory)][string]$Evidence,
        [Parameter(Mandatory)][int]$Occurrence,
        [Parameter(Mandatory)][int]$Line)

    $normalizedEvidence = ConvertTo-NormalizedEvidence -Evidence $Evidence
    $normalizedEvidence = "$normalizedEvidence [occurrence $Occurrence]"
    $id = "$Category|$RelativePath|$normalizedEvidence"
    return [pscustomobject][ordered]@{
        id = $id
        category = $Category
        stage = Get-MigrationStage -RelativePath $RelativePath -Category $Category -Evidence $Evidence
        path = $RelativePath
        evidence = $normalizedEvidence
        line = $Line
    }
}

function Add-MatchesForContent {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][System.Collections.Generic.List[object]]$Findings,
        [Parameter(Mandatory)][string]$Category,
        [Parameter(Mandatory)][regex]$Pattern,
        [Parameter(Mandatory)][string]$RelativePath,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Content)

    $occurrences = @{}
    foreach ($match in $Pattern.Matches($Content)) {
        $matchEvidence = ConvertTo-NormalizedEvidence -Evidence $match.Value
        $occurrence = 1
        if ($occurrences.ContainsKey($matchEvidence)) {
            $occurrence = $occurrences[$matchEvidence] + 1
        }

        $occurrences[$matchEvidence] = $occurrence
        $prefix = $Content.Substring(0, $match.Index)
        $line = 1 + [regex]::Matches($prefix, "\r\n|\r|\n").Count
        $Findings.Add((New-Finding `
            -Category $Category `
            -RelativePath $RelativePath `
            -Evidence $match.Value `
            -Occurrence $occurrence `
            -Line $line)) | Out-Null
    }
}

function Add-TaskResultMatchesForContent {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][System.Collections.Generic.List[object]]$Findings,
        [Parameter(Mandatory)][string]$RelativePath,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Content)

    if ([string]::IsNullOrEmpty($Content)) {
        return
    }

    $taskNames = [System.Collections.Generic.HashSet[string]]::new(
        [StringComparer]::OrdinalIgnoreCase)
    $taskSourcePatterns = @(
        [regex]::new(
            '\bTask(?:\s*<[^;=]+>)?\s+(?<name>[A-Za-z_]\w*)'),
        [regex]::new(
            '\.ContinueWith\s*\(\s*(?<name>[A-Za-z_]\w*)\s*=>'),
        [regex]::new(
            '(?s)\bvar\s+(?<name>[A-Za-z_]\w*)\s*=\s*[^;]*' +
            '(?:[A-Za-z_]\w*Async\s*\(|Task\s*\.\s*' +
            '(?:Run|Delay|WhenAll|WhenAny|FromResult)\s*\()[^;]*;')
    )
    foreach ($taskSourcePattern in $taskSourcePatterns) {
        foreach ($match in $taskSourcePattern.Matches($Content)) {
            $taskNames.Add($match.Groups['name'].Value) | Out-Null
        }
    }

    $directTaskExpressionPattern = [regex]::new(
        '(?s)(?:[A-Za-z_]\w*Async\s*\([^;]*\)|' +
        'Task\s*\.\s*(?:Run|Delay|WhenAll|WhenAny|FromResult)\s*\([^;]*\)|' +
        '\.ContinueWith\s*\([^;]*\))\s*$')
    $resultPattern = [regex]::new('\.Result\b')
    $receiverPattern = [regex]::new('(?<name>[A-Za-z_]\w*)\s*$')
    $occurrence = 0
    foreach ($match in $resultPattern.Matches($Content)) {
        $statementStart = $Content.LastIndexOf(';', $match.Index)
        $statementPrefix = $Content.Substring(
            $statementStart + 1,
            $match.Index - $statementStart - 1)
        $receiverMatch = $receiverPattern.Match($statementPrefix)
        $isTaskReceiver = $receiverMatch.Success -and
            ($taskNames.Contains($receiverMatch.Groups['name'].Value) -or
             $receiverMatch.Groups['name'].Value.EndsWith(
                 'Task',
                 [StringComparison]::OrdinalIgnoreCase))
        if (-not $isTaskReceiver -and
            -not $directTaskExpressionPattern.IsMatch($statementPrefix)) {
            continue
        }

        $occurrence++
        $prefix = $Content.Substring(0, $match.Index)
        $line = 1 + [regex]::Matches($prefix, "\r\n|\r|\n").Count
        $Findings.Add((New-Finding `
            -Category 'blocking-wait' `
            -RelativePath $RelativePath `
            -Evidence $match.Value `
            -Occurrence $occurrence `
            -Line $line)) | Out-Null
    }
}

function Add-DatabaseQueryMatchesForContent {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][System.Collections.Generic.List[object]]$Findings,
        [Parameter(Mandatory)][regex]$Pattern,
        [Parameter(Mandatory)][string]$RelativePath,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Content)

    if ([string]::IsNullOrEmpty($Content)) {
        return
    }

    $databaseSourceNames = [System.Collections.Generic.HashSet[string]]::new(
        [StringComparer]::Ordinal)
    $contextDeclarationPatterns = @(
        [regex]::new(
            '\bEchoglossianDbContext\s*\??\s+(?<name>[A-Za-z_]\w*)'),
        [regex]::new(
            '(?<name>[A-Za-z_]\w*)\s*=\s*new\s+EchoglossianDbContext\s*\('),
        [regex]::new(
            '\b(?:var|EchoglossianDbContext)\s+(?<name>[A-Za-z_]\w*)\s*=\s*' +
            '(?:await\s+)?[^;=]*?\.\s*CreateDbContext(?:Async)?\s*\('),
        [regex]::new(
            '\b(?:TryScheduleRead(?:<[^;]+?>)?|new\s+PersistenceWriteRequest)\s*\(' +
            '[^;]*?\(\s*(?<name>[A-Za-z_]\w*)\s*,\s*[A-Za-z_]\w*\s*\)\s*=>')
    )
    foreach ($contextDeclarationPattern in $contextDeclarationPatterns) {
        foreach ($match in $contextDeclarationPattern.Matches($Content)) {
            $databaseSourceNames.Add($match.Groups['name'].Value) | Out-Null
        }
    }

    if ($databaseSourceNames.Count -eq 0) {
        return
    }

    $queryAliasPattern = [regex]::new(
        '(?s)\b(?:var|IQueryable(?:<[^;=]+>)?|' +
        'IOrderedQueryable(?:<[^;=]+>)?|IEnumerable(?:<[^;=]+>)?|' +
        'IOrderedEnumerable(?:<[^;=]+>)?|DbSet(?:<[^;=]+>)?)' +
        '\s+(?<name>[A-Za-z_]\w*)\s*=\s*(?<value>.+)$')
    $foreachPattern = [regex]::new(
        '(?s)\bforeach\s*\([^;{}]*?\bin\b(?<source>[^;{}]*?)\)')
    $asyncTerminalPattern = [regex]::new(
        '(?s)^\s*await\b.*\.\s*' + $Pattern.ToString().Replace('\s*\(', 'Async\s*\('))
    # Keep calls in a predicate separate from operators on the outer query.
    # Balanced parentheses preserve the outer source across nested predicate calls.
    $predicatePattern = [regex]::new(
        '\.\s*(?:Where|Select|SelectMany|OrderBy(?:Descending)?|ThenBy(?:Descending)?|GroupBy)\s*' +
        '\((?:[^()]|\((?<depth>)|\)(?<-depth>))*(?(depth)(?!))\)')
    $occurrences = @{}
    $statementStart = 0
    while ($statementStart -lt $Content.Length) {
        $statementEnd = $Content.IndexOf(';', $statementStart)
        if ($statementEnd -lt 0) {
            $statementEnd = $Content.Length
        }

        $statement = $Content.Substring(
            $statementStart,
            $statementEnd - $statementStart)
        $escapedDatabaseSourceNames = @($databaseSourceNames | ForEach-Object {
            [regex]::Escape($_)
        })
        $databaseSourcePattern = [regex]::new(
            '\b(?:' + ($escapedDatabaseSourceNames -join '|') + ')\b')
        $localViewPattern = [regex]::new(
            $databaseSourcePattern.ToString() +
            '(?:\s*\.\s*[A-Za-z_]\w*)*\s*\.\s*Local\b')
        $queryMatches = @($Pattern.Matches($statement))
        $predicates = @($predicatePattern.Matches($statement))
        $querySegmentStart = 0
        $hasDatabaseTerminal = $false
        foreach ($match in $queryMatches) {
            $prefixStart = $querySegmentStart
            $predicate = $predicates | Where-Object {
                $match.Index -gt $_.Index -and $match.Index -lt ($_.Index + $_.Length)
            } | Select-Object -First 1
            if ($null -ne $predicate) {
                $prefixStart = [Math]::Max($prefixStart, $predicate.Index)
            }
            else {
                $querySegmentStart = $match.Index + $match.Length
            }

            $queryPrefix = $statement.Substring(
                $prefixStart,
                $match.Index - $prefixStart)
            if ($databaseSourcePattern.IsMatch(
                    $localViewPattern.Replace($queryPrefix, ''))) {
                $hasDatabaseTerminal = $true
                $matchEvidence = ConvertTo-NormalizedEvidence -Evidence $match.Value
                $occurrence = 1
                if ($occurrences.ContainsKey($matchEvidence)) {
                    $occurrence = $occurrences[$matchEvidence] + 1
                }

                $occurrences[$matchEvidence] = $occurrence
                $absoluteMatchIndex = $statementStart + $match.Index
                $prefix = $Content.Substring(0, $absoluteMatchIndex)
                $line = 1 + [regex]::Matches($prefix, "\r\n|\r|\n").Count
                $Findings.Add((New-Finding `
                    -Category 'sync-ef-query' `
                    -RelativePath $RelativePath `
                    -Evidence $match.Value `
                    -Occurrence $occurrence `
                    -Line $line)) | Out-Null
            }
        }

        $foreachMatches = @($foreachPattern.Matches($statement))
        foreach ($match in $foreachMatches) {
            $foreachSource = $match.Groups['source'].Value
            if (-not $databaseSourcePattern.IsMatch(
                    $localViewPattern.Replace($foreachSource, '')) -or
                $Pattern.IsMatch($foreachSource)) {
                continue
            }

            $matchEvidence = 'foreach ('
            $occurrence = 1
            if ($occurrences.ContainsKey($matchEvidence)) {
                $occurrence = $occurrences[$matchEvidence] + 1
            }

            $occurrences[$matchEvidence] = $occurrence
            $absoluteMatchIndex = $statementStart + $match.Index
            $prefix = $Content.Substring(0, $absoluteMatchIndex)
            $line = 1 + [regex]::Matches($prefix, "\r\n|\r|\n").Count
            $Findings.Add((New-Finding `
                -Category 'sync-ef-query' `
                -RelativePath $RelativePath `
                -Evidence $matchEvidence `
                -Occurrence $occurrence `
                -Line $line)) | Out-Null
        }

        if (-not $hasDatabaseTerminal -and $foreachMatches.Count -eq 0) {
            $queryAliasMatch = $queryAliasPattern.Match($statement)
            if ($queryAliasMatch.Success) {
                $value = $localViewPattern.Replace($queryAliasMatch.Groups['value'].Value, '')
                # The RHS must start from the DB source or a set selector taking
                # that source. A mention in a nested lambda does not taint the alias.
                $aliasSourcePattern = '^\s*(?:await\s+)?(?:' +
                    $databaseSourcePattern.ToString() + '\s*(?:\.|$)|' +
                    '(?:[A-Za-z_]\w*\s*\.\s*)*[A-Za-z_]\w*\s*\(\s*' +
                    $databaseSourcePattern.ToString() + '\s*[,)]'
                if (-not $asyncTerminalPattern.IsMatch($value) -and
                    $value -cmatch ($aliasSourcePattern + ')')) {
                    $databaseSourceNames.Add(
                        $queryAliasMatch.Groups['name'].Value) | Out-Null
                }
            }
        }

        $statementStart = $statementEnd + 1
    }
}

function Get-ReviewedCategory {
    param(
        [Parameter(Mandatory)][object]$Finding,
        [Parameter(Mandatory)][AllowEmptyCollection()][AllowEmptyString()][string[]]$Lines)

    $index = $Finding.line - 1
    $line = $Lines[$index].Trim()
    $previousLine = if ($index -gt 0) { $Lines[$index - 1].Trim() } else { '' }

    # These constructs stay visible in the report. Only the exact reviewed
    # operations below are observations. Other calls in the same file still fail.
    if ($Finding.category -eq 'direct-db-context') {
        if ($Finding.path -ceq 'Echoglossian.cs' -and
            $line -ceq 'await using (var context = new EchoglossianDbContext(ConfigDirectory))' -and
            ($index + 2) -lt $Lines.Length -and
            $Lines[$index + 2].Trim() -ceq 'await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);') {
            return 'startup-db-context'
        }
        if ($Finding.path -ceq 'EFCoreSqlite/EchoglossianDbContextFactory.cs' -and
            $line -ceq 'return new EchoglossianDbContext(optionsBuilder.Options);') {
            return 'design-time-db-context'
        }
    }

    if ($Finding.category -ne 'blocking-wait') {
        return $Finding.category
    }

    switch -CaseSensitive ($Finding.path) {
        'GeneralHelpers/NativeFontRuntime.cs' {
            if ($line -ceq 'var results = pending.Work.GetAwaiter().GetResult();') {
                # The tick checks completion before handing the same request to a private helper.
                # Require both ends of that handoff and reject any additional caller in this file.
                $guardedCall = 'if (this.pendingNativeFonts is { } pending) { ' +
                    'if (!pending.Work.IsCompleted) { return; } ' +
                    'this.pendingNativeFonts = null; this.CompleteNativeFontPreparation(pending, canApply); }'
                $reader = 'private void CompleteNativeFontPreparation(PendingNativeFonts pending, bool canApply) { ' +
                    'using var cancellation = pending.Cancellation; try { ' + $line
                $prefix = ConvertTo-NormalizedEvidence -Evidence ($Lines[0..$index] -join ' ')
                if ($prefix.Contains($guardedCall) -and
                    $prefix.EndsWith($reader, [StringComparison]::Ordinal) -and
                    [regex]::Matches(($Lines -join ' '), '\bCompleteNativeFontPreparation\b').Count -eq 2) {
                    return 'completed-task-result'
                }
            }
        }
        'GeneralHelpers/AsyncSerialActionPump.cs' {
            if ($line -cin @(
                    'return this.idleSignal.Wait(timeout);',
                    'var idleReached = this.idleSignal.Wait(timeout);',
                    'return idleReached && workerToWait.Wait(timeout);',
                    'this.queueSignal.Wait();')) {
                return 'non-db-worker-wait'
            }
        }
        'NativeUI/Helpers/ActionItemDetailUiRuntime.cs' {
            if ($line -ceq 'overlay.Semaphore.Wait();') {
                return 'non-db-overlay-wait'
            }
        }
        'NativeUI/AddonHandlers/Common/TooltipHandler.cs' {
            if ($Finding.evidence.StartsWith('.Result ') -and
                $line -cin @(
                    '!task.Result.HasValue ||',
                    'task.Result.Value.TextNodes,',
                    'task.Result.Value.AtkValues,',
                    'task.Result.Value.StringArrayValues,') -and
                (@($Lines[([Math]::Max(0, $index - 14))..$index]) -join ' ') -cmatch
                    'if \(task.Status != TaskStatus\.RanToCompletion \|\|') {
                return 'completed-task-result'
            }
        }
        'PluginUI/TranslatorMetricsWindow.cs' {
            if ($line -ceq 'var result = completedTask.GetAwaiter().GetResult();' -and
                (@($Lines[([Math]::Max(0, $index - 24))..$index]) -join ' ') -cmatch
                    'if \(this\.activeRetranslationTask is not \{ IsCompleted: true \} completedTask\)') {
                return 'completed-task-result'
            }
        }
        { $_ -cmatch '^Translators/(AmazonTranslate|GTranslate|LibreTranslate|Yandex)Translator\.cs$' } {
            if ($line -ceq 'return this.TranslateAsync(text, sourceLanguage, targetLanguage).Result ?? string.Empty;') {
                return 'non-db-provider-wait'
            }
        }
        { $_ -cmatch '^Translators/(ChatGPT|Claude|DeepSeek|Gemini|LmStudio|Ollama|OpenRouter|YandexPublic)Translator\.cs$' } {
            if ($previousLine -ceq 'return this.TranslateAsync(text, sourceLanguage, targetLanguage)' -and
                $line -ceq '.GetAwaiter().GetResult() ?? string.Empty;') {
                return 'non-db-provider-wait'
            }
        }
        'Translators/MicrosoftTranslator.cs' {
            if ($line -ceq 'return this.TranslateAsync(text, sourceLanguage, targetLanguage).GetAwaiter().GetResult() ?? string.Empty;') {
                return 'non-db-provider-wait'
            }
        }
        'Translators/GoogleTranslator.cs' {
            if ($previousLine -ceq '2 => this.TranslateUsingV2(text, sourceLanguage, targetLanguage)' -and
                $line -ceq '.GetAwaiter().GetResult() ?? string.Empty,') {
                return 'non-db-provider-wait'
            }
        }
        'Translators/DeepLTranslator.cs' {
            if (($previousLine -ceq 'return this.FreeTranslateAsync(text, sourceLanguage, targetLanguage)' -and
                 $line -ceq '.Result;') -or
                ($index -ge 3 -and
                 $Lines[$index - 3].Trim() -ceq 'var translation = this.deeplClient?.TranslateTextAsync(' -and
                 $line -ceq 'FormatTargetLanguageCode(targetLanguage)).Result;')) {
                return 'non-db-provider-wait'
            }
        }
    }

    return $Finding.category
}

function Test-ReviewedFinding {
    param([Parameter(Mandatory)][object]$Finding)

    return $Finding.category -cin @(
        'startup-db-context', 'design-time-db-context', 'completed-task-result',
        'non-db-worker-wait', 'non-db-overlay-wait', 'non-db-provider-wait')
}

function Get-BaselineFindings {
    param([Parameter(Mandatory)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return @()
    }

    $baseline = Get-Content -Raw -Encoding utf8 -LiteralPath $Path | ConvertFrom-Json
    if ($baseline.schemaVersion -ne 1) {
        throw "Unsupported synchronous database audit baseline schema version: $($baseline.schemaVersion)."
    }

    return @($baseline.allowedFindings)
}

function Write-Baseline {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Findings,
        [Parameter(Mandatory)][string]$Path)

    $directory = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($directory)) {
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
    }

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add('{')
    $lines.Add('  "schemaVersion": 1,')
    $lines.Add('  "allowedFindings": [')
    $sortedFindings = @($Findings | Sort-Object id)
    for ($index = 0; $index -lt $sortedFindings.Count; $index++) {
        $finding = $sortedFindings[$index]
        $suffix = if ($index -lt ($sortedFindings.Count - 1)) { ',' } else { '' }
        $lines.Add('    {')
        $lines.Add(('      "id": "{0}",' -f (ConvertTo-JsonString -Value $finding.id)))
        $lines.Add(('      "category": "{0}",' -f (ConvertTo-JsonString -Value $finding.category)))
        $lines.Add(('      "stage": "{0}",' -f (ConvertTo-JsonString -Value $finding.stage)))
        $lines.Add(('      "path": "{0}",' -f (ConvertTo-JsonString -Value $finding.path)))
        $lines.Add(('      "evidence": "{0}"' -f (ConvertTo-JsonString -Value $finding.evidence)))
        $lines.Add("    }$suffix")
    }

    $lines.Add('  ]')
    $lines.Add('}')
    Write-Utf8NoBom -Path $Path -Content ([string]::Join("`n", $lines) + "`n")
}

function Write-Report {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Findings,
        [Parameter(Mandatory)][string]$Path)

    $reportLines = [System.Collections.Generic.List[string]]::new()
    $reportLines.Add('# Synchronous Database Hot-Path Inventory')
    $reportLines.Add('')
    $reportLines.Add('Generated by `scripts/audit-sync-db-hotpaths.ps1`.')
    $reportLines.Add('')
    $reportLines.Add("Total findings: $($Findings.Count)")
    $reportLines.Add('')
    $prohibited = @($Findings | Where-Object { -not (Test-ReviewedFinding $_) })
    $reportLines.Add("Prohibited findings: $($prohibited.Count)")
    $reportLines.Add('')
    $reportLines.Add("Reviewed observations: $($Findings.Count - $prohibited.Count)")

    foreach ($stageGroup in ($Findings | Group-Object stage | Sort-Object Name)) {
        $reportLines.Add('')
        $reportLines.Add("## $($stageGroup.Name)")
        foreach ($pathGroup in ($stageGroup.Group | Group-Object path | Sort-Object Name)) {
            $reportLines.Add('')
            $reportLines.Add("### $($pathGroup.Name)")
            foreach ($finding in ($pathGroup.Group | Sort-Object line, category, evidence, id)) {
                $reportLines.Add(
                    ('- Line {0}: `{1}` - `{2}`' -f `
                        $finding.line,
                        $finding.category,
                        $finding.evidence))
            }
        }
    }

    $directory = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($directory)) {
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
    }

    Write-Utf8NoBom `
        -Path $Path `
        -Content ([string]::Join("`n", $reportLines) + "`n")
}

function ConvertTo-JsonString {
    param([Parameter(Mandatory)][string]$Value)

    $builder = [System.Text.StringBuilder]::new()
    foreach ($character in $Value.ToCharArray()) {
        $codePoint = [int][char]$character
        if ($codePoint -eq 34) {
            $null = $builder.Append('\"')
        }
        elseif ($codePoint -eq 92) {
            $null = $builder.Append('\\')
        }
        elseif ($codePoint -eq 8) {
            $null = $builder.Append('\b')
        }
        elseif ($codePoint -eq 9) {
            $null = $builder.Append('\t')
        }
        elseif ($codePoint -eq 10) {
            $null = $builder.Append('\n')
        }
        elseif ($codePoint -eq 12) {
            $null = $builder.Append('\f')
        }
        elseif ($codePoint -eq 13) {
            $null = $builder.Append('\r')
        }
        elseif ($codePoint -lt 32) {
            $null = $builder.Append(('\u{0:x4}' -f $codePoint))
        }
        else {
            $null = $builder.Append($character)
        }
    }

    return $builder.ToString()
}

function Write-Utf8NoBom {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Content)

    [System.IO.File]::WriteAllText(
        $Path,
        $Content,
        [System.Text.UTF8Encoding]::new($false))
}

function Test-EquivalentFindingContract {
    param(
        [Parameter(Mandatory)][object]$CurrentFinding,
        [Parameter(Mandatory)][object]$BaselineFinding)

    foreach ($propertyName in @('id', 'category', 'stage', 'path', 'evidence')) {
        if (-not [string]::Equals(
                [string]$CurrentFinding.$propertyName,
                [string]$BaselineFinding.$propertyName,
                [StringComparison]::Ordinal)) {
            return $false
        }
    }

    return $true
}

$resolvedRepositoryRoot = (Resolve-Path -LiteralPath $RepositoryRoot).Path.TrimEnd('\', '/')
$directPatterns = @(
    [pscustomobject]@{ Category = 'sync-ef-save'; Pattern = '(?<!Async)\bSaveChanges\s*\(' },
    [pscustomobject]@{ Category = 'sync-ef-transaction'; Pattern = '(?<!Async)\bBeginTransaction\s*\(' },
    [pscustomobject]@{ Category = 'sync-ef-migrate'; Pattern = '\.\s*Database\s*\.\s*(?:Migrate|EnsureCreated|EnsureDeleted|CanConnect|GetAppliedMigrations|GetPendingMigrations|OpenConnection)\s*\(' },
    [pscustomobject]@{
        Category = 'sync-sql-command'
        Pattern = '\b(?:Execute(?:Sql|SqlRaw|SqlInterpolated|NonQuery|Reader|Scalar)|OpenDbConnection)\s*\('
    },
    [pscustomobject]@{ Category = 'sync-ef-bulk-write'; Pattern = '\bExecute(?:Update|Delete)\s*\(' },
    [pscustomobject]@{ Category = 'direct-db-context'; Pattern = '\bnew\s+EchoglossianDbContext\s*\(' },
    [pscustomobject]@{
        Category = 'blocking-wait'
        Pattern = '(?:\.\s*Wait(?:All|Any)?\s*\(|' +
            '\.GetAwaiter\s*\(\s*\)\s*\.GetResult\s*\()'
    }
)

$persistenceHelperPattern = [regex]::new(
    '(?<helper>ReferenceTextPersistenceHelper|ActionTooltipPersistenceHelper|' +
    'ItemTooltipPersistenceHelper|TraitPersistenceHelper|' +
    'StringArrayDataPersistenceHelper|GameWindowPersistenceHelper|' +
    'TranslationFailurePersistenceHelper|LlmCapabilityPersistenceHelper)' +
    '\s*\.\s*(?<method>Find\w*|Insert\w*|Record\w*|Upsert\w*)(?<!Async)\s*\(')

$databaseQueryPattern = [regex]::new(
    '(?<!Async)\b(?:Aggregate|All|Any|Average|Contains|Count|ElementAt|' +
    'ElementAtOrDefault|Find|First|FirstOrDefault|Last|LastOrDefault|' +
    'LongCount|Max|Min|Single|SingleOrDefault|Sum|ToArray|ToDictionary|' +
    'ToHashSet|ToList|ToLookup)\s*\(')

$sourceFiles = [System.Collections.Generic.List[System.IO.FileInfo]]::new()
foreach ($sourceFile in Get-ChildItem `
        -LiteralPath $resolvedRepositoryRoot `
        -Recurse `
        -File `
        -Filter '*.cs') {
    $sourceFiles.Add($sourceFile)
}

$findings = [System.Collections.Generic.List[object]]::new()
foreach ($sourceFile in ($sourceFiles | Sort-Object FullName)) {
    $relativePath = ConvertTo-NormalizedPath -Path $sourceFile.FullName.Substring($resolvedRepositoryRoot.Length).TrimStart('\', '/')
    if (Test-ExcludedPath -RelativePath $relativePath) {
        continue
    }

    $firstFindingIndex = $findings.Count
    $sourceContent = Get-Content -Raw -Encoding utf8 -LiteralPath $sourceFile.FullName
    $content = ConvertTo-CodeOnlyContent -Content $sourceContent
    foreach ($directPattern in $directPatterns) {
        Add-MatchesForContent `
            -Findings $findings `
            -Category $directPattern.Category `
            -Pattern ([regex]::new($directPattern.Pattern)) `
            -RelativePath $relativePath `
            -Content $content
    }

    Add-TaskResultMatchesForContent `
        -Findings $findings `
        -RelativePath $relativePath `
        -Content $content

    Add-MatchesForContent `
        -Findings $findings `
        -Category 'persistence-helper-call' `
        -Pattern $persistenceHelperPattern `
        -RelativePath $relativePath `
        -Content $content

    Add-DatabaseQueryMatchesForContent `
        -Findings $findings `
        -Pattern $databaseQueryPattern `
        -RelativePath $relativePath `
        -Content $content

    if ($findings.Count -gt $firstFindingIndex) {
        $lines = $content -split '\r\n|\r|\n'
        for ($index = $firstFindingIndex; $index -lt $findings.Count; $index++) {
            $finding = $findings[$index]
            $category = Get-ReviewedCategory -Finding $finding -Lines $lines
            if ($category -cne $finding.category) {
                $finding.category = $category
                $finding.id = "$category|$($finding.path)|$($finding.evidence)"
            }
        }
    }
}

$currentFindings = @($findings | Sort-Object id, line -Unique)
Write-Report -Findings $currentFindings -Path $ReportPath

if ($UpdateBaseline) {
    Write-Baseline -Findings $currentFindings -Path $BaselinePath
}

$baselineFindings = @(Get-BaselineFindings -Path $BaselinePath)
$baselineById = [System.Collections.Generic.Dictionary[string, object]]::new(
    [StringComparer]::Ordinal)
foreach ($finding in $baselineFindings) {
    $baselineById[[string]$finding.id] = $finding
}

$currentById = [System.Collections.Generic.Dictionary[string, object]]::new(
    [StringComparer]::Ordinal)
foreach ($finding in $currentFindings) {
    $currentById[[string]$finding.id] = $finding
}

$unexpected = @($currentFindings | Where-Object {
        -not $baselineById.ContainsKey([string]$_.id)
    })
$resolved = @($baselineFindings | Where-Object {
        -not $currentById.ContainsKey([string]$_.id)
    })
$changed = @($baselineFindings | Where-Object {
        $currentById.ContainsKey([string]$_.id) -and
        -not (Test-EquivalentFindingContract `
            -CurrentFinding $currentById[[string]$_.id] `
            -BaselineFinding $_)
    })

$prohibited = @($currentFindings | Where-Object { -not (Test-ReviewedFinding $_) })
if ($unexpected.Count -gt 0 -or $resolved.Count -gt 0 -or $changed.Count -gt 0 -or
    ($Enforce -and $prohibited.Count -gt 0)) {
    $messages = [System.Collections.Generic.List[string]]::new()
    if ($Enforce) {
        foreach ($finding in $prohibited) {
            $messages.Add("prohibited sync database finding: $($finding.id) (line $($finding.line))")
        }
    }
    foreach ($finding in $unexpected) {
        $messages.Add("unexpected sync database finding: $($finding.id)")
    }

    foreach ($finding in $resolved) {
        $messages.Add("resolved baseline finding: $($finding.id)")
    }

    foreach ($finding in $changed) {
        $messages.Add("changed baseline finding: $($finding.id)")
    }

    throw ($messages -join [Environment]::NewLine)
}

Write-Host "Synchronous database hot-path audit passed: $($prohibited.Count) prohibited, $($currentFindings.Count - $prohibited.Count) reviewed."
foreach ($stageGroup in ($currentFindings | Group-Object stage | Sort-Object Name)) {
    Write-Host "$($stageGroup.Name): $($stageGroup.Count)"
}

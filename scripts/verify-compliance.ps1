# Copyright (c) Erickson Lopez. MIT License.
<#
.SYNOPSIS
    Canonical zero-tolerance ecosystem and repository compliance verifier for EricksonLopez.* (.NET 10).
.DESCRIPTION
    Can be executed either:
    1. Against a single .NET repository via -RepoPath (defaults to current working directory '.').
    2. From the umbrella workspace root against a specific -Repo or all active dotnet-* repos (-All / auto-detected when run at umbrella root).

    Enforces:
    - Rule 1: No legacy docs/testing-roadmap.md requirement; kebab-case.md naming in docs/.
    - Rule 2: Exact Count == 1 top-level type per .cs file in src/ with #if/#elif/#else/#endif branch awareness, filename-to-type matching, rejecting 0-type files, multi-type files, and manual multi-file partial splits.
    - Rule 3: Expanded <NoWarn>, #pragma warning disable, [SuppressMessage], & .editorconfig governance in src/ + LangVersion=14.0, AnalysisLevel=10.0-recommended, standalone Directory.Build.props, global.json pinning.
    - Rule 4: Universal Stryker.NET validation (break >= 95 across all tiers T0..T5, concurrency <= 2, zero ignore-mutations, safe ignore-methods, 4-point registration).
    - Rule 5: Multi-family PackageProjectUrl mappings, strict ASCII 'Erickson Lopez', clean UTF-8 MIT headers without mojibake, ericksonlopezf@gmail.com, zero ./local-packages or local NuGet feeds, zero [Obsolete], zero Spanish text, case-sensitive Markdown links, CHANGELOG.md/Release Please/GitHub Actions SHA-40 pinning.
.PARAMETER RepoPath
    Target repository path to audit. Defaults to current directory ('.'). Alias: RootDirectory.
.PARAMETER Repo
    Optional repository directory name under workspace root (e.g., dotnet-security).
.PARAMETER All
    When specified (or when run from umbrella workspace root without src/), audits all active dotnet-* repositories.
#>

[CmdletBinding()]
param (
    [Alias("RootDirectory")]
    [string]$RepoPath = ".",
    [string]$Repo = "",
    [switch]$All
)

$ErrorActionPreference = "Stop"

$resolvedInputPath = (Resolve-Path -Path $RepoPath).Path
$scriptDir = $PSScriptRoot
$umbrellaRoot = (Resolve-Path (Join-Path $scriptDir "..")).Path

# Determine orchestrator (multi-repo) vs single-repo execution mode
$hasSrcInTarget = Test-Path (Join-Path $resolvedInputPath "src")
$isUmbrellaRoot = ($resolvedInputPath.TrimEnd('\', '/') -ieq $umbrellaRoot.TrimEnd('\', '/')) -and (-not $hasSrcInTarget)

if (-not [string]::IsNullOrWhiteSpace($Repo)) {
    $singleTarget = Join-Path $umbrellaRoot $Repo
    if (-not (Test-Path $singleTarget)) {
        Write-Error "Repository '$Repo' not found at '$singleTarget'."
        exit 1
    }
    $resolvedInputPath = (Resolve-Path $singleTarget).Path
    $isUmbrellaRoot = $false
}

if ($All -or ($isUmbrellaRoot -and [string]::IsNullOrWhiteSpace($Repo))) {
    Write-Host "================================================================================" -ForegroundColor Cyan
    Write-Host "  ERICKSONLOPEZ.* MASTER ECOSYSTEM COMPLIANCE & ARCHITECTURE AUDITOR            " -ForegroundColor Cyan
    Write-Host "================================================================================" -ForegroundColor Cyan

    # Exclude Category C commercial / excluded directories
    $excludedRepos = @("dotnet-licensing", "ericksonlopez-api", "dapper-extensions-pg")
    $targetRepos = Get-ChildItem -Path $umbrellaRoot -Directory -Filter "dotnet-*" |
        Where-Object { $excludedRepos -notcontains $_.Name.ToLowerInvariant() -and $_.Name -notlike "dapper-extensions-*" } |
        Sort-Object Name

    $summary = @()
    $failedRepos = 0
    $passedRepos = 0

    foreach ($r in $targetRepos) {
        $repoName = $r.Name
        Write-Host "`n>>> Running canonical compliance audit for $repoName..." -ForegroundColor Cyan
        $proc = Start-Process -FilePath "powershell.exe" `
            -ArgumentList "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"", "-RepoPath", "`"$($r.FullName)`"" `
            -WorkingDirectory $r.FullName -NoNewWindow -PassThru -Wait

        if ($proc.ExitCode -eq 0) {
            $passedRepos++
            $summary += [PSCustomObject]@{ Repository = $repoName; Status = "PASS"; ExitCode = 0 }
        } else {
            $failedRepos++
            $summary += [PSCustomObject]@{ Repository = $repoName; Status = "FAIL"; ExitCode = $proc.ExitCode }
        }
    }

    Write-Host "`n================================================================================" -ForegroundColor Cyan
    Write-Host "  ECOSYSTEM AUDIT SUMMARY                                                       " -ForegroundColor Cyan
    Write-Host "================================================================================" -ForegroundColor Cyan
    $summary | Format-Table -AutoSize
    Write-Host "`nResults: $passedRepos Passed, $failedRepos Failed." -ForegroundColor $(if ($failedRepos -eq 0) { "Green" } else { "Yellow" })

    if ($failedRepos -gt 0) {
        Write-Host "FAILED: $failedRepos repository domain(s) have compliance violations." -ForegroundColor Red
        exit 1
    }
    Write-Host "SUCCESS: 100% Ecosystem Compliance & Architecture Verified. Zero violations." -ForegroundColor Green
    exit 0
}

# ==============================================================================
# SINGLE-REPOSITORY COMPLIANCE VERIFIER
# ==============================================================================
$targetRoot = $resolvedInputPath
$repoName = Split-Path $targetRoot -Leaf
$violations = 0
$excludedDirPattern = '[\\/](bin|obj|\.git|\.vs|\.agents|scratch|TestResults|BenchmarkDotNet\.Artifacts|StrykerOutput|artifacts|node_modules|MEGA-AUDIT|MEGA-AUDITORIA)[\\/]'
$historicalAuditPattern = '[\\/](docs[\\/]audits|audit-reports)[\\/]'
$mojibakePattern = "\uFFFD|\u00C2\u00A9|\u00C3\u00B3|\u00C3\u00A1|\u00C3\u00A9|\u00C3\u00AD|\u00C3\u00BA|\u00C3\u00B1|\u00E2\u20AC[\u201C\u201D\u2122\u0153\u009D\u00A2\u00A6]|\u00E2\u0153\u00A8|\u00F0\u0178"

function Add-Violation {
    param([string]$Message)
    Write-Host "  [FAIL] $Message" -ForegroundColor Red
    $script:violations++
}

function Strip-CSharpCommentsOnly {
    param([string]$SourceText)
    # Remove block and line comments while keeping string literals and exact newline counts intact.
    $pattern = '("""[\s\S]*?"""|@"(?:[^"]|"")*"|"(?:\\.|[^"\\])*"|''(?:\\.|[^''\\])*''|/\*[\s\S]*?\*/|//[^\r\n]*)'
    return [System.Text.RegularExpressions.Regex]::Replace($SourceText, $pattern, {
        param($m)
        $val = $m.Value
        if ($val.StartsWith('/*') -or $val.StartsWith('//')) {
            $nlCount = 0
            for ($idx = 0; $idx -lt $val.Length; $idx++) {
                if ($val[$idx] -eq "`n") { $nlCount++ }
            }
            if ($nlCount -eq 0) { return " " }
            return ("`n" * $nlCount)
        }
        return $val
    })
}

function Strip-CSharpCommentsAndStrings {
    param([string]$SourceText)
    # Replace raw strings, verbatim strings, normal strings, char literals, block comments, and line comments
    # while preserving exact newline counts so line numbers and preprocessor directives stay aligned.
    $pattern = '("""[\s\S]*?"""|@"(?:[^"]|"")*"|"(?:\\.|[^"\\])*"|''(?:\\.|[^''\\])*''|/\*[\s\S]*?\*/|//[^\r\n]*)'
    return [System.Text.RegularExpressions.Regex]::Replace($SourceText, $pattern, {
        param($m)
        $val = $m.Value
        $nlCount = 0
        for ($idx = 0; $idx -lt $val.Length; $idx++) {
            if ($val[$idx] -eq "`n") { $nlCount++ }
        }
        if ($nlCount -eq 0) { return " " }
        return ("`n" * $nlCount)
    })
}

function Test-CaseSensitiveRelativePath {
    param([string]$BaseDir, [string]$RelativePath)
    $clean = $RelativePath.Replace('/', '\')
    if ([System.IO.Path]::IsPathRooted($clean)) { return $false }
    $current = (Resolve-Path $BaseDir -ErrorAction SilentlyContinue)
    if (-not $current) { return $false }
    $curPath = $current.Path

    $segments = $clean -split '\\' | Where-Object { $_ -ne '' -and $_ -ne '.' }
    foreach ($seg in $segments) {
        if ($seg -eq '..') {
            $parent = Split-Path $curPath -Parent
            if ([string]::IsNullOrEmpty($parent)) { return $false }
            $curPath = $parent
            continue
        }
        if (-not (Test-Path $curPath)) { return $false }
        $entries = [System.IO.Directory]::GetFileSystemEntries($curPath)
        $matchedEntry = $null
        foreach ($entry in $entries) {
            $leaf = [System.IO.Path]::GetFileName($entry)
            if ($leaf -ceq $seg) {
                $matchedEntry = $entry
                break
            }
        }
        if (-not $matchedEntry) { return $false }
        $curPath = $matchedEntry
    }
    return (Test-Path $curPath)
}

function Test-ProjectIsPureContractsOnly {
    param([System.IO.FileInfo]$CsprojFile)
    $rawProj = [System.IO.File]::ReadAllText($CsprojFile.FullName)
    if ($rawProj -match '<ExcludeFromStryker>\s*true\s*</ExcludeFromStryker>') {
        return $true
    }
    $projDir = $CsprojFile.DirectoryName
    $csFiles = Get-ChildItem -Path $projDir -Recurse -Filter "*.cs" -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
    if (-not $csFiles -or $csFiles.Count -eq 0) { return $true }

    foreach ($cs in $csFiles) {
        $text = Strip-CSharpCommentsAndStrings ([System.IO.File]::ReadAllText($cs.FullName))
        if ($text -match '\b(if|else|switch|for|foreach|while|do|try|catch|throw|return|yield|await)\b' -or
            $text -match '=>') {
            return $false
        }
        if ($text -match '\b(class|struct|record)\b' -and $text -match '\([^\)]*\)\s*\{') {
            return $false
        }
    }
    return $true
}

Write-Host "==================================================" -ForegroundColor Cyan
Write-Host "  REPOSITORY COMPLIANCE & ARCHITECTURE AUDITOR    " -ForegroundColor Cyan
Write-Host "  Repository: $repoName" -ForegroundColor Cyan
Write-Host "==================================================" -ForegroundColor Cyan

# Determine repo classification and universal >= 95% mutation threshold (ADR-064)
$isConsumerApp = ($repoName -ieq "dotnet-enterprise-api")
$isCategoryB = ($repoName -ieq "dotnet-observability" -or $repoName -ieq "dotnet-ecosystem")
$tierMinBreak = 95

$expectedSlug = if ($repoName -match '^dotnet-(.+)$') { $Matches[1].ToLowerInvariant() } else { $repoName.ToLowerInvariant() }
$expectedProjectUrl = "https://ericksonlopez.dev/$expectedSlug"

# ------------------------------------------------------------------------------
# [1/11] Documentation kebab-case naming (Rule 1 & Rule 5)
# ------------------------------------------------------------------------------
Write-Host "`n[1/11] Checking documentation file naming (kebab-case.md; no testing-roadmap.md requirement)..." -ForegroundColor Yellow
$badDocNames = 0
$rootReservedDocs = @(
    "README.md", "LICENSE", "SECURITY.md", "SUPPORT.md",
    "CONTRIBUTING.md", "CODE_OF_CONDUCT.md", "CHANGELOG.md",
    "GOVERNANCE.md", "AUDIT.md", "BOUNDARY.md", "MEGA-AUDIT.md", "PROJECT.md"
)

$docsPath = Join-Path $targetRoot "docs"
if (Test-Path $docsPath) {
    $docsFiles = Get-ChildItem -Path $docsPath -Recurse -Filter "*.md" -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch $excludedDirPattern -and $_.FullName -notmatch $historicalAuditPattern -and $_.Name -notmatch '^(AUDIT|MEGA-AUDIT)\.md$' }
    foreach ($doc in $docsFiles) {
        $fn = $doc.Name
        $isValidAdr = $fn -cmatch '^ADR-\d{3}-[a-z0-9]+(-[a-z0-9]+)*\.md$'
        $isValidKebab = ($fn -ceq $fn.ToLowerInvariant()) -and ($fn -cmatch '^[a-z0-9]+(-[a-z0-9]+)*\.md$')
        if (-not $isValidKebab -and -not $isValidAdr) {
            Add-Violation "Non-kebab-case doc in docs/: $($doc.FullName)"
            $badDocNames++
        }
    }
    if (Test-Path (Join-Path $targetRoot ".git")) {
        $trackedDocs = @(git -C $targetRoot ls-files -- "docs/*.md" "docs/**/*.md" 2>$null)
        foreach ($td in $trackedDocs) {
            if ([string]::IsNullOrWhiteSpace($td)) { continue }
            $normTd = $td.Replace('/', '\')
            if ($normTd -match $excludedDirPattern -or $normTd -match $historicalAuditPattern) { continue }
            $fn = ($td -split '[\\/]')[-1]
            if ($fn -match '^(AUDIT|MEGA-AUDIT)\.md$') { continue }
            $isValidAdr = $fn -cmatch '^ADR-\d{3}-[a-z0-9]+(-[a-z0-9]+)*\.md$'
            $isValidKebab = ($fn -ceq $fn.ToLowerInvariant()) -and ($fn -cmatch '^[a-z0-9]+(-[a-z0-9]+)*\.md$')
            if (-not $isValidAdr -and -not $isValidKebab) {
                Add-Violation "Git index case mismatch (non-kebab-case tracked path in docs/): $td (use two-step 'git mv' on Windows NTFS)"
                $badDocNames++
            }
        }
    }
}

$rootMdFiles = Get-ChildItem -Path $targetRoot -Depth 0 -Filter "*.md" -File -ErrorAction SilentlyContinue
foreach ($doc in $rootMdFiles) {
    $fn = $doc.Name
    if ($rootReservedDocs -contains $fn) { continue }
    $isValidKebab = ($fn -ceq $fn.ToLowerInvariant()) -and ($fn -cmatch '^[a-z0-9]+(-[a-z0-9]+)*\.md$')
    if (-not $isValidKebab) {
        Add-Violation "Non-kebab-case root doc: $($doc.FullName)"
        $badDocNames++
    }
}
if ($badDocNames -eq 0) { Write-Host "  [OK] All documentation files satisfy kebab-case naming." -ForegroundColor Green }

# ------------------------------------------------------------------------------
# [2/11] Canonical MIT headers, clean UTF-8 (no mojibake), strict ASCII 'Erickson Lopez'
# ------------------------------------------------------------------------------
Write-Host "`n[2/11] Checking canonical MIT headers, UTF-8 integrity & ASCII 'Erickson Lopez'..." -ForegroundColor Yellow
$headerIssues = 0

$headerSearchRoots = @("src", "tests", "benchmarks", "samples", "scripts", ".github\workflows") |
    ForEach-Object { Join-Path $targetRoot $_ } |
    Where-Object { Test-Path $_ }

if ($headerSearchRoots.Count -gt 0) {
    $headerFiles = Get-ChildItem -Path $headerSearchRoots -Recurse -Include "*.cs", "*.ps1", "*.js", "*.ts", "*.yml", "*.yaml" -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch $excludedDirPattern -and $_.FullName -notmatch $historicalAuditPattern -and $_.FullName -notmatch '[\\/]Snapshots[\\/]' -and $_.Name -notmatch '\.(verified|received)\.cs$' }
    foreach ($hf in $headerFiles) {
        $firstLine = Get-Content $hf.FullName -TotalCount 1 -Encoding UTF8 -ErrorAction SilentlyContinue
        $ext = $hf.Extension.ToLowerInvariant()
        if ($ext -eq ".ps1") {
            if ([string]::IsNullOrWhiteSpace($firstLine) -or ($firstLine -cnotmatch '^# Copyright \(c\) Erickson Lopez\. MIT License\.\s*$')) {
                Add-Violation "Missing pure ASCII MIT header '# Copyright (c) Erickson Lopez. MIT License.' in $($hf.FullName)"
                $headerIssues++
            }
            $psBytes = [System.IO.File]::ReadAllBytes($hf.FullName)
            if ($psBytes.Length -ge 3 -and $psBytes[0] -eq 0xEF -and $psBytes[1] -eq 0xBB -and $psBytes[2] -eq 0xBF) {
                Add-Violation "Prohibited UTF-8 BOM in PowerShell script $($hf.FullName)"
                $headerIssues++
            }
            foreach ($b in $psBytes) {
                if ($b -gt 0x7F) {
                    Add-Violation "Non-ASCII byte (0x$($b.ToString('X2'))) in PowerShell script $($hf.FullName) (must be pure ASCII <= 0x7F)"
                    $headerIssues++
                    break
                }
            }
        } elseif ($ext -in @(".cs", ".js", ".ts")) {
            if ([string]::IsNullOrWhiteSpace($firstLine) -or ($firstLine -cnotmatch '^// Copyright \u00A9 Erickson Lopez\. MIT License\.\s*$')) {
                Add-Violation "Missing canonical line-1 MIT header '// Copyright [00A9] Erickson Lopez. MIT License.' in $($hf.FullName)"
                $headerIssues++
            }
        } elseif ($ext -in @(".yml", ".yaml")) {
            if ([string]::IsNullOrWhiteSpace($firstLine) -or ($firstLine -cnotmatch '^# Copyright \u00A9 Erickson Lopez\. MIT License\.\s*$')) {
                Add-Violation "Missing canonical line-1 MIT header '# Copyright [00A9] Erickson Lopez. MIT License.' in $($hf.FullName)"
                $headerIssues++
            }
        }
        if ($firstLine -match "\u00C2\u00A9" -or $firstLine -cmatch "Erickson L\u00F3pez") {
            Add-Violation "Mojibake or accented author name in header of $($hf.FullName)"
            $headerIssues++
        }
    }
}

$editorConfigPath = Join-Path $targetRoot ".editorconfig"
if (Test-Path $editorConfigPath) {
    $ecFirst = Get-Content $editorConfigPath -TotalCount 1 -Encoding UTF8 -ErrorAction SilentlyContinue
    if ([string]::IsNullOrWhiteSpace($ecFirst) -or ($ecFirst -cnotmatch '^# Copyright \u00A9 Erickson Lopez\. MIT License\.\s*$')) {
        Add-Violation "Missing canonical line-1 MIT header '# Copyright [00A9] Erickson Lopez. MIT License.' in $editorConfigPath"
        $headerIssues++
    }
    $ecRaw = [System.IO.File]::ReadAllText($editorConfigPath, [System.Text.Encoding]::UTF8)
    if ($ecRaw -cmatch "Erickson L\u00F3pez" -or $ecRaw -match $mojibakePattern) {
        Add-Violation "Accented 'Erickson Lopez' or UTF-8 mojibake detected in $editorConfigPath"
        $headerIssues++
    }
}

$xmlProjectFiles = Get-ChildItem -Path $targetRoot -Recurse -Include "*.csproj", "*.props", "*.targets", "*.slnx", "nuget.config", "NuGet.Config" -File -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch $excludedDirPattern -and $_.FullName -notmatch $historicalAuditPattern }
foreach ($xf in $xmlProjectFiles) {
    $rawXml = [System.IO.File]::ReadAllText($xf.FullName, [System.Text.Encoding]::UTF8)
    if ($rawXml -cmatch "Erickson L\u00F3pez" -or $rawXml -match $mojibakePattern) {
        Add-Violation "Accented 'Erickson Lopez' or UTF-8 mojibake detected in $($xf.FullName)"
        $headerIssues++
    }
}

$identityFiles = Get-ChildItem -Path $targetRoot -Recurse -Include "*.cs", "*.md", "*.json", "*.yml", "*.yaml", "*.ps1", "*.js", "*.ts", "*.nuspec" -File -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch $excludedDirPattern -and $_.FullName -notmatch $historicalAuditPattern -and $_.Name -notmatch '^(AUDIT|MEGA-AUDIT)\.md$' }
foreach ($idf in $identityFiles) {
    $rawId = [System.IO.File]::ReadAllText($idf.FullName, [System.Text.Encoding]::UTF8)
    if ($rawId -cmatch "Erickson L\u00F3pez") {
        Add-Violation "Non-ASCII accented 'Erickson Lopez' detected in $($idf.FullName)"
        $headerIssues++
    }
    if ($idf.Name -ne "verify-compliance.ps1" -and ($rawId -match $mojibakePattern)) {
        Add-Violation "UTF-8 mojibake detected in $($idf.FullName)"
        $headerIssues++
    }
}
if ($headerIssues -eq 0) { Write-Host "  [OK] MIT headers, UTF-8 integrity, and ASCII 'Erickson Lopez' verified." -ForegroundColor Green }

# ------------------------------------------------------------------------------
# [3/11] Exact Count == 1 Top-Level Type Per File & Filename Parity in src/ (Rule 2)
# ------------------------------------------------------------------------------
Write-Host "`n[3/11] Checking exact Count == 1 top-level type & filename parity in src/ (branch-aware)..." -ForegroundColor Yellow
$typeCountErrors = 0
$srcDir = Join-Path $targetRoot "src"
$srcCsFiles = @()
if (Test-Path $srcDir) {
    $srcCsFiles = Get-ChildItem -Path $srcDir -Recurse -Filter "*.cs" -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
}

$partialDeclarations = @{}
$typeDeclRegex = [regex]'^(?:(?:public|internal|protected|private|file)\s+)?(?:(?:sealed|abstract|static|partial|readonly|ref|unsafe|new)\s+)*(?:(?:record\s+struct|record\s+class|class|struct|record|interface|enum)\s+([A-Za-z_][A-Za-z0-9_]*)|delegate\s+[^(\r\n]+?\s+([A-Za-z_][A-Za-z0-9_]*))\s*(?:<([^>]*)>)?'

foreach ($cs in $srcCsFiles) {
    $raw = [System.IO.File]::ReadAllText($cs.FullName, [System.Text.Encoding]::UTF8)
    $cleaned = Strip-CSharpCommentsAndStrings $raw
    $lines = $cleaned -split "`r?`n"

    $projDir = $cs.DirectoryName
    while ($projDir -and ($projDir.Length -ge $srcDir.Length)) {
        $hasCsproj = Get-ChildItem -Path $projDir -Depth 0 -Filter "*.csproj" -File -ErrorAction SilentlyContinue
        if ($hasCsproj) { break }
        $projDir = Split-Path $projDir -Parent
    }
    if (-not $projDir) { $projDir = $srcDir }

    $braceDepth = 0
    $namespaceDepth = 0
    $pendingBlockNamespace = $false

    $condStack = New-Object 'System.Collections.Generic.Stack[object]'
    $rootCount = 0
    $primaryTypeName = $null

    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        $trimmed = $line.Trim()

        if ($trimmed -match '^#\s*if\b') {
            $frame = @{
                Branches   = (New-Object 'System.Collections.Generic.List[int]')
                Current    = 0
                AtTopLevel = ($braceDepth -eq $namespaceDepth)
            }
            $condStack.Push($frame)
            continue
        }
        if ($trimmed -match '^#\s*elif\b' -or $trimmed -match '^#\s*else\b') {
            if ($condStack.Count -gt 0) {
                $top = $condStack.Peek()
                if ($top.AtTopLevel) {
                    $top.Branches.Add($top.Current)
                    $top.Current = 0
                }
            }
            continue
        }
        if ($trimmed -match '^#\s*endif\b') {
            if ($condStack.Count -gt 0) {
                $done = $condStack.Pop()
                if ($done.AtTopLevel) {
                    $done.Branches.Add($done.Current)
                    $minB = ($done.Branches | Measure-Object -Minimum).Minimum
                    $maxB = ($done.Branches | Measure-Object -Maximum).Maximum
                    if ($minB -ne $maxB -or $maxB -gt 1) {
                        Add-Violation "Conditional #if/#else top-level type count mismatch ($minB..$maxB) in $($cs.FullName):$($i + 1)"
                        $typeCountErrors++
                    }
                    $resolvedBranchCount = $maxB
                    if ($condStack.Count -gt 0 -and $condStack.Peek().AtTopLevel) {
                        $condStack.Peek().Current += $resolvedBranchCount
                    } else {
                        $rootCount += $resolvedBranchCount
                    }
                }
            }
            continue
        }

        if ($trimmed -match '^#') { continue }

        if ($braceDepth -eq $namespaceDepth -and $trimmed -match '^namespace\s+[A-Za-z_][A-Za-z0-9_.]*\s*(\{|$)') {
            if ($trimmed -notmatch ';\s*$') {
                if ($trimmed -match '\{') {
                    $namespaceDepth++
                } else {
                    $pendingBlockNamespace = $true
                }
            }
        }

        if ($braceDepth -eq $namespaceDepth) {
            $m = $typeDeclRegex.Match($trimmed)
            if ($m.Success) {
                $typeName = if ($m.Groups[1].Success) { $m.Groups[1].Value } else { $m.Groups[2].Value }
                if (-not $primaryTypeName) { $primaryTypeName = $typeName }

                if ($condStack.Count -gt 0 -and $condStack.Peek().AtTopLevel) {
                    $condStack.Peek().Current++
                } else {
                    $rootCount++
                }

                if ($trimmed -match '\bpartial\b') {
                    $arity = 0
                    if ($m.Groups[3].Success -and -not [string]::IsNullOrWhiteSpace($m.Groups[3].Value)) {
                        $arity = ($m.Groups[3].Value -split ',').Count
                    }
                    $partialKey = "$projDir|$typeName`$arity"
                    if (-not $partialDeclarations.ContainsKey($partialKey)) {
                        $partialDeclarations[$partialKey] = New-Object 'System.Collections.Generic.List[string]'
                    }
                    $partialDeclarations[$partialKey].Add($cs.FullName)
                }
            }
        }

        foreach ($ch in $line.ToCharArray()) {
            if ($ch -eq '{') {
                if ($pendingBlockNamespace) {
                    $namespaceDepth++
                    $pendingBlockNamespace = $false
                }
                $braceDepth++
            } elseif ($ch -eq '}') {
                if ($braceDepth -eq $namespaceDepth -and $namespaceDepth -gt 0) {
                    $namespaceDepth--
                }
                if ($braceDepth -gt 0) {
                    $braceDepth--
                }
            }
        }
    }

    if ($rootCount -ne 1) {
        Add-Violation "File in src/ must declare exact Count == 1 top-level type (found $rootCount): $($cs.FullName)"
        $typeCountErrors++
    } elseif ($primaryTypeName) {
        $fileBase = $cs.BaseName
        $escapedType = [regex]::Escape($primaryTypeName)
        $matchesType = ($fileBase -ceq $primaryTypeName) -or
                       ($fileBase -cmatch "^${escapedType}(?:(?:Of)?T(?:\d+(?:T\d+)*)?|\.T|\.?Generic|Static|Void|Companion|Projected|\`\d+)$") -or
                       ($fileBase -cmatch "^Typed${escapedType}$")
        if (-not $matchesType) {
            Add-Violation "Filename '$($cs.Name)' in src/ does not match top-level type '$primaryTypeName' ($($cs.FullName))"
            $typeCountErrors++
        }
    }
}

foreach ($pk in $partialDeclarations.Keys) {
    $files = $partialDeclarations[$pk] | Select-Object -Unique
    if ($files.Count -gt 1) {
        Add-Violation "Prohibited manual multi-file partial split in src/ for '$pk': $($files -join ', ')"
        $typeCountErrors++
    }
}
if ($typeCountErrors -eq 0) { Write-Host "  [OK] 100% compliance with exact Count == 1 top-level type & filename parity in src/." -ForegroundColor Green }

# ------------------------------------------------------------------------------
# [4/11] Zero [Obsolete] attributes in src/
# ------------------------------------------------------------------------------
Write-Host "`n[4/11] Checking zero [Obsolete] attributes in src/..." -ForegroundColor Yellow
$obsoleteCount = 0
foreach ($cs in $srcCsFiles) {
    $lines = Get-Content $cs.FullName -Encoding UTF8
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^\s*\[(System\.)?Obsolete\b' -and $lines[$i] -notmatch '^\s*//') {
            Add-Violation "Prohibited [Obsolete] attribute in $($cs.FullName):$($i + 1)"
            $obsoleteCount++
        }
    }
}
if ($obsoleteCount -eq 0) { Write-Host "  [OK] Zero [Obsolete] attributes in src/." -ForegroundColor Green }

# ------------------------------------------------------------------------------
# [5/11] ImplicitUsings=disable, zero GlobalUsings.cs, zero <Using Include>, LangVersion, AnalysisLevel, global.json
# ------------------------------------------------------------------------------
Write-Host "`n[5/11] Checking ImplicitUsings=disable, GlobalUsings.cs, LangVersion=14.0, AnalysisLevel=10.0-recommended & global.json..." -ForegroundColor Yellow
$msbuildIssues = 0

$globalUsingsFiles = Get-ChildItem -Path $targetRoot -Recurse -Filter "GlobalUsings.cs" -File -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch $excludedDirPattern }
foreach ($guf in $globalUsingsFiles) {
    Add-Violation "Prohibited GlobalUsings.cs file detected: $($guf.FullName)"
    $msbuildIssues++
}

foreach ($xf in $xmlProjectFiles) {
    if ($xf.Extension -eq ".slnx" -or $xf.Extension -ieq ".config") { continue }
    $rawXml = [System.IO.File]::ReadAllText($xf.FullName, [System.Text.Encoding]::UTF8)
    if ($rawXml -match '<ImplicitUsings>\s*enable\s*</ImplicitUsings>') {
        Add-Violation "Prohibited <ImplicitUsings>enable</ImplicitUsings> in $($xf.FullName)"
        $msbuildIssues++
    }
    if ($rawXml -match '<Using\s+Include=') {
        Add-Violation "Prohibited global <Using Include=...> directive in $($xf.FullName)"
        $msbuildIssues++
    }
    if ($rawXml -match '<LangVersion>\s*(latest|preview)\s*</LangVersion>') {
        Add-Violation "Floating <LangVersion>$($Matches[1])</LangVersion> prohibited (must pin 14.0) in $($xf.FullName)"
        $msbuildIssues++
    }
    if ($rawXml -match '<AnalysisLevel>\s*latest[^<]*</AnalysisLevel>') {
        Add-Violation "Floating <AnalysisLevel>latest*</AnalysisLevel> prohibited (must pin 10.0-recommended) in $($xf.FullName)"
        $msbuildIssues++
    }
    if ($rawXml -match 'NetArchTest\.(Rules|eNhancedEdition)') {
        Add-Violation "Prohibited NetArchTest dependency ('$($Matches[0])') in $($xf.FullName) (use BCL System.Reflection assertions)."
        $msbuildIssues++
    }

    $tfmMatches = [regex]::Matches($rawXml, '<(TargetFramework|TargetFrameworks|DefaultTargetFrameworks)\b[^>]*>([^<]+)</\1>')
    $isRoslynAnalyzerOrGeneratorProj = ($xf.Extension -ieq ".csproj") -and (
        ($rawXml -match '<IsRoslynComponent>\s*true\s*</IsRoslynComponent>') -or
        ($rawXml -match '<EnforceExtendedAnalyzerRules>\s*true\s*</EnforceExtendedAnalyzerRules>') -or
        ($xf.FullName -match '[\\/]src[\\/]' -and $xf.BaseName -match '(\.Analyzers?|\.SourceGenerators?|\.Generators?)$')
    )
    foreach ($tm in $tfmMatches) {
        $tfmVal = $tm.Groups[2].Value.Trim()
        if ($tfmVal -match '\b(net8\.0|net9\.0)\b') {
            Add-Violation "Prohibited EOL target framework ('$tfmVal') in $($xf.FullName) (must target net10.0, or netstandard2.0 exclusively for Roslyn Analyzer/Generator projects)."
            $msbuildIssues++
        }
        if ($tfmVal -match '\bnetstandard2\.0\b' -and (-not $isRoslynAnalyzerOrGeneratorProj)) {
            Add-Violation "Prohibited netstandard2.0 target framework ('$tfmVal') on non-Roslyn project/props $($xf.FullName)."
            $msbuildIssues++
        }
        if ($isRoslynAnalyzerOrGeneratorProj -and ($tfmVal -ne 'netstandard2.0')) {
            Add-Violation "Roslyn Analyzer/Generator project $($xf.FullName) must target strictly netstandard2.0 (found '$tfmVal')."
            $msbuildIssues++
        }
    }
    if ($rawXml -match 'Condition="[^"]*\b(net8\.0|net9\.0)\b[^"]*"') {
        Add-Violation "Prohibited legacy EOL TFM MSBuild Condition ('$($Matches[0])') in $($xf.FullName)."
        $msbuildIssues++
    }
}

$srcDirForAot = Join-Path $targetRoot "src"
if (-not $isConsumerApp -and (Test-Path $srcDirForAot)) {
    $srcCsprojsForAot = Get-ChildItem -Path $srcDirForAot -Recurse -Filter "*.csproj" -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
    $rootPropsPathForAot = Join-Path $targetRoot "Directory.Build.props"
    $rootPropsForAot = if (Test-Path $rootPropsPathForAot) { [System.IO.File]::ReadAllText($rootPropsPathForAot, [System.Text.Encoding]::UTF8) } else { "" }
    $srcPropsPathForAot = Join-Path $srcDirForAot "Directory.Build.props"
    $srcPropsForAot = if (Test-Path $srcPropsPathForAot) { [System.IO.File]::ReadAllText($srcPropsPathForAot, [System.Text.Encoding]::UTF8) } else { "" }
    $targetsPathForAot = Join-Path $targetRoot "Directory.Build.targets"
    $targetsForAot = if (Test-Path $targetsPathForAot) { [System.IO.File]::ReadAllText($targetsPathForAot, [System.Text.Encoding]::UTF8) } else { "" }

    $propsSetsAotTrue = ($rootPropsForAot -match '<IsAotCompatible(?:\s+Condition="[^"]*")?>\s*true\s*</IsAotCompatible>')
    $propsSetsTrimTrue = ($rootPropsForAot -match '<EnableTrimAnalyzer(?:\s+Condition="[^"]*")?>\s*true\s*</EnableTrimAnalyzer>')
    $targetsDisablesTrimWhenAotFalse = ($targetsForAot -match 'Condition="[^"]*IsAotCompatible[^"]*==\s*''false''[^"]*"[\s\S]*?<EnableTrimAnalyzer>\s*false\s*</EnableTrimAnalyzer>')

    foreach ($sp in $srcCsprojsForAot) {
        $spRaw = [System.IO.File]::ReadAllText($sp.FullName, [System.Text.Encoding]::UTF8)
        if ($spRaw -match '<IsPackable>\s*false\s*</IsPackable>') { continue }

        $spTfm = ""
        if ($spRaw -match '<(?:TargetFramework|TargetFrameworks)\b[^>]*>([^<]+)</(?:TargetFramework|TargetFrameworks)>') {
            $spTfm = $Matches[1].Trim()
        }
        $isRoslynProj = ($spRaw -match '<IsRoslynComponent>\s*true\s*</IsRoslynComponent>') -or
                        ($spRaw -match '<EnforceExtendedAnalyzerRules>\s*true\s*</EnforceExtendedAnalyzerRules>') -or
                        ($sp.BaseName -match '(\.Analyzers?|\.SourceGenerators?|\.Generators?)$' -and $spTfm -eq 'netstandard2.0')
        if ($isRoslynProj) { continue }

        $hasExAotPartial = ($spRaw -match 'EX-AOT-PARTIAL')
        $effAot = if ($propsSetsAotTrue) { "true" } else { "" }
        if ($srcPropsForAot -match '<IsAotCompatible(?:\s+Condition="[^"]*")?>\s*(true|false)\s*</IsAotCompatible>') {
            $effAot = $Matches[1].ToLowerInvariant()
        }
        if ($spRaw -match '<IsAotCompatible(?:\s+Condition="[^"]*")?>\s*(true|false)\s*</IsAotCompatible>') {
            $effAot = $Matches[1].ToLowerInvariant()
        }

        $effTrim = if ($propsSetsTrimTrue) { "true" } else { "" }
        if ($srcPropsForAot -match '<EnableTrimAnalyzer(?:\s+Condition="[^"]*")?>\s*(true|false)\s*</EnableTrimAnalyzer>') {
            $effTrim = $Matches[1].ToLowerInvariant()
        }
        if ($spRaw -match '<EnableTrimAnalyzer(?:\s+Condition="[^"]*")?>\s*(true|false)\s*</EnableTrimAnalyzer>') {
            $effTrim = $Matches[1].ToLowerInvariant()
        } elseif ($effAot -eq 'false' -and $targetsDisablesTrimWhenAotFalse) {
            $effTrim = "false"
        }

        if ($effAot -ne 'false') {
            if ($effAot -ne 'true') {
                Add-Violation "Packable non-Roslyn src/ project '$($sp.Name)' must set IsAotCompatible=true (or IsAotCompatible=false with EX-AOT-PARTIAL)."
                $msbuildIssues++
            } elseif ($effTrim -ne 'true' -and (-not $hasExAotPartial)) {
                Add-Violation "Packable IsAotCompatible=true project '$($sp.Name)' must have EnableTrimAnalyzer=true (found '$effTrim')."
                $msbuildIssues++
            }
        } else {
            if ($effTrim -eq 'true') {
                Add-Violation "IsAotCompatible=false project '$($sp.Name)' must also disable EnableTrimAnalyzer=false (effective EnableTrimAnalyzer='true')."
                $msbuildIssues++
            }
            if (-not $hasExAotPartial) {
                Add-Violation "IsAotCompatible=false project '$($sp.Name)' missing EX-AOT-PARTIAL justification comment."
                $msbuildIssues++
            }
        }
    }
}

$allCsForNetArch = Get-ChildItem -Path $targetRoot -Recurse -Filter "*.cs" -File -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch $excludedDirPattern -and $_.FullName -notmatch $historicalAuditPattern }
foreach ($csf in $allCsForNetArch) {
    $csRaw = [System.IO.File]::ReadAllText($csf.FullName, [System.Text.Encoding]::UTF8)
    if ($csRaw -match '\bNetArchTest\b') {
        Add-Violation "Prohibited NetArchTest reference in $($csf.FullName) (must use BCL System.Reflection)."
        $msbuildIssues++
    }
}

$propsPath = Join-Path $targetRoot "Directory.Build.props"
$propsContent = ""
if (-not (Test-Path $propsPath)) {
    Add-Violation "Missing standalone Directory.Build.props at repository root."
    $msbuildIssues++
} else {
    $propsContent = [System.IO.File]::ReadAllText($propsPath, [System.Text.Encoding]::UTF8)
    $requiredProps = @(
        @{ Name = "LangVersion=14.0"; Pattern = '<LangVersion>\s*14\.0\s*</LangVersion>' },
        @{ Name = "AnalysisLevel=10.0-recommended"; Pattern = '<AnalysisLevel>\s*10\.0-recommended\s*</AnalysisLevel>' },
        @{ Name = "Nullable=enable"; Pattern = '<Nullable>\s*enable\s*</Nullable>' },
        @{ Name = "ImplicitUsings=disable"; Pattern = '<ImplicitUsings>\s*disable\s*</ImplicitUsings>' },
        @{ Name = "TreatWarningsAsErrors=true"; Pattern = '<TreatWarningsAsErrors>\s*true\s*</TreatWarningsAsErrors>' },
        @{ Name = "WarningLevel=5"; Pattern = '<WarningLevel>\s*5\s*</WarningLevel>' },
        @{ Name = "EnforceCodeStyleInBuild=true"; Pattern = '<EnforceCodeStyleInBuild>\s*true\s*</EnforceCodeStyleInBuild>' },
        @{ Name = "Deterministic=true"; Pattern = '<Deterministic>\s*true\s*</Deterministic>' },
        @{ Name = "NuGetAudit=true"; Pattern = '<NuGetAudit>\s*true\s*</NuGetAudit>' },
        @{ Name = "NuGetAuditMode=all"; Pattern = '<NuGetAuditMode>\s*all\s*</NuGetAuditMode>' },
        @{ Name = "NuGetAuditLevel=low"; Pattern = '<NuGetAuditLevel>\s*low\s*</NuGetAuditLevel>' }
    )
    foreach ($rp in $requiredProps) {
        if ($propsContent -notmatch $rp.Pattern) {
            Add-Violation "Standalone Directory.Build.props must explicitly declare $($rp.Name)."
            $msbuildIssues++
        }
    }
    if (-not $isConsumerApp -and $propsContent -notmatch 'STRYKER_MUTATION_RUN') {
        Add-Violation "Directory.Build.props missing STRYKER_MUTATION_RUN SignAssembly guard for Stryker.NET compatibility."
        $msbuildIssues++
    }
}

$globalJsonPath = Join-Path $targetRoot "global.json"
if (-not (Test-Path $globalJsonPath)) {
    Add-Violation "Missing global.json (must pin sdk.version=10.0.100, rollForward=latestFeature, allowPrerelease=false)."
    $msbuildIssues++
} else {
    try {
        $gj = Get-Content $globalJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($gj.sdk.version -ne "10.0.100" -or $gj.sdk.rollForward -ne "latestFeature" -or $gj.sdk.allowPrerelease -ne $false) {
            Add-Violation "Non-compliant global.json (expected version=10.0.100, rollForward=latestFeature, allowPrerelease=false)."
            $msbuildIssues++
        }
    } catch {
        Add-Violation "Invalid JSON in global.json."
        $msbuildIssues++
    }
}
if ($msbuildIssues -eq 0) { Write-Host "  [OK] MSBuild compiler pinning, standalone Directory.Build.props, and global.json verified." -ForegroundColor Green }

# ------------------------------------------------------------------------------
# [6/11] Expanded <NoWarn>, #pragma, [SuppressMessage], & .editorconfig Governance in src/ (Rule 3)
# ------------------------------------------------------------------------------
Write-Host "`n[6/11] Checking expanded <NoWarn>, #pragma, [SuppressMessage], and .editorconfig governance in src/..." -ForegroundColor Yellow
$noWarnViolations = 0

$prohibitedCodes = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
@(
    "CS0419", "CS1570", "CS1571", "CS1572", "CS1573", "CS1574", "CS1591",
    "CS0618", "CS0619", "CA1707", "IDE1006", "CA1852", "CA1822", "CA1848", "CA1873", "CA1515", "SYSLIB0057",
    "CA2100", "CA2007", "CA2012", "CA2016", "CA1001", "CA2000", "CA2213",
    "NU1901", "NU1902", "NU1903", "NU1904"
) | ForEach-Object { [void]$prohibitedCodes.Add($_) }
3001..3012 | ForEach-Object { [void]$prohibitedCodes.Add("CA$_") }
5350..5405 | ForEach-Object { [void]$prohibitedCodes.Add("CA$_") }
2026..2121 | ForEach-Object { [void]$prohibitedCodes.Add("IL$_") }
3050..3056 | ForEach-Object { [void]$prohibitedCodes.Add("IL$_") }
8600..8632 | ForEach-Object { [void]$prohibitedCodes.Add("CS$_") }

$neverSilencedCodes = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
@(
    "NU1901", "NU1902", "NU1903", "NU1904"
) | ForEach-Object { [void]$neverSilencedCodes.Add($_) }
2026..2121 | ForEach-Object { [void]$neverSilencedCodes.Add("IL$_") }
3050..3056 | ForEach-Object { [void]$neverSilencedCodes.Add("IL$_") }
8600..8632 | ForEach-Object { [void]$neverSilencedCodes.Add("CS$_") }

$nuGetAuditCodes = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
@("NU1901", "NU1902", "NU1903", "NU1904") | ForEach-Object { [void]$nuGetAuditCodes.Add($_) }

function Find-CodesInString {
    param(
        [string]$Value,
        [System.Collections.Generic.HashSet[string]]$CodeSet
    )
    if ([string]::IsNullOrWhiteSpace($Value)) { return @() }
    # Strip balanced MSBuild $(...) property/function expressions so cleanup expressions
    # such as Replace(';NU1903', '') do not trigger false positives.
    $sb = New-Object System.Text.StringBuilder
    $i = 0
    while ($i -lt $Value.Length) {
        if ($i + 1 -lt $Value.Length -and $Value[$i] -eq '$' -and $Value[$i + 1] -eq '(') {
            $depth = 1
            $i += 2
            while ($i -lt $Value.Length -and $depth -gt 0) {
                if ($Value[$i] -eq '(') { $depth++ }
                elseif ($Value[$i] -eq ')') { $depth-- }
                $i++
            }
            [void]$sb.Append(' ')
        } else {
            [void]$sb.Append($Value[$i])
            $i++
        }
    }
    $found = @()
    $tokens = $sb.ToString() -split '[;,\s]+' | Where-Object { $_ }
    foreach ($tok in $tokens) {
        $trimmedTok = $tok.Trim()
        if ($CodeSet.Contains($trimmedTok)) {
            $found += $trimmedTok
        }
    }
    return $found
}

function Find-ProhibitedCodesInString {
    param([string]$Value)
    return (Find-CodesInString -Value $Value -CodeSet $prohibitedCodes)
}

$srcProjects = @()
if (Test-Path $srcDir) {
    $srcProjects = Get-ChildItem -Path $srcDir -Recurse -Filter "*.csproj" -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
}

foreach ($xf in $xmlProjectFiles) {
    if ($xf.Extension -notin @(".csproj", ".props", ".targets")) { continue }
    $rawProjXmlText = [System.IO.File]::ReadAllText($xf.FullName, [System.Text.Encoding]::UTF8)
    if ($rawProjXmlText -match '<NuGetAudit>\s*false\s*</NuGetAudit>') {
        Add-Violation "Prohibited <NuGetAudit>false</NuGetAudit> in $($xf.FullName)"
        $noWarnViolations++
    }
    try {
        [xml]$projXml = $rawProjXmlText
        if ($xf.FullName -eq $propsPath) {
            $pgNodes = $projXml.SelectNodes("//PropertyGroup")
            foreach ($pg in $pgNodes) {
                $cond = [string]$pg.GetAttribute("Condition")
                $isNonSrcGroup = ($cond -match "IsTestProject|tests|benchmarks|samples|MEGA-AUDIT")
                foreach ($nwNode in $pg.SelectNodes("NoWarn | WarningsNotAsErrors")) {
                    if (-not $isNonSrcGroup) {
                        $bad = Find-CodesInString -Value $nwNode.InnerText -CodeSet $prohibitedCodes
                        if ($bad.Count -gt 0) {
                            Add-Violation "Prohibited suppression ($($bad -join ', ')) in $($xf.FullName) <$($nwNode.Name)>"
                            $noWarnViolations++
                        }
                    } elseif ($nwNode.Name -eq "NoWarn") {
                        $bad = Find-CodesInString -Value $nwNode.InnerText -CodeSet $neverSilencedCodes
                        if ($bad.Count -gt 0) {
                            Add-Violation "Never-silenced diagnostic ($($bad -join ', ')) in $($xf.FullName) non-src <NoWarn>"
                            $noWarnViolations++
                        }
                    } else {
                        $bad = Find-CodesInString -Value $nwNode.InnerText -CodeSet $nuGetAuditCodes
                        if ($bad.Count -gt 0) {
                            Add-Violation "Never-silenced NuGetAudit diagnostic ($($bad -join ', ')) in $($xf.FullName) <$($nwNode.Name)>"
                            $noWarnViolations++
                        }
                    }
                }
            }
        } elseif ($xf.FullName -match '[\\/]src[\\/]' -and $xf.Extension -ieq '.csproj') {
            foreach ($nwNode in $projXml.SelectNodes("//NoWarn | //WarningsNotAsErrors")) {
                $bad = Find-CodesInString -Value $nwNode.InnerText -CodeSet $prohibitedCodes
                if ($bad.Count -gt 0) {
                    Add-Violation "Prohibited suppression ($($bad -join ', ')) in $($xf.FullName) <$($nwNode.Name)>"
                    $noWarnViolations++
                }
            }
        } else {
            foreach ($nwNode in $projXml.SelectNodes("//NoWarn")) {
                $bad = Find-CodesInString -Value $nwNode.InnerText -CodeSet $neverSilencedCodes
                if ($bad.Count -gt 0) {
                    Add-Violation "Never-silenced diagnostic ($($bad -join ', ')) in $($xf.FullName) <NoWarn>"
                    $noWarnViolations++
                }
            }
            foreach ($nwNode in $projXml.SelectNodes("//WarningsNotAsErrors")) {
                $bad = Find-CodesInString -Value $nwNode.InnerText -CodeSet $nuGetAuditCodes
                if ($bad.Count -gt 0) {
                    Add-Violation "Never-silenced NuGetAudit diagnostic ($($bad -join ', ')) in $($xf.FullName) <WarningsNotAsErrors>"
                    $noWarnViolations++
                }
            }
        }
    } catch {
        Add-Violation "Failed to parse XML in $($xf.FullName): $_"
        $noWarnViolations++
    }
}

$smPattern = '\[(?<target>(?:assembly|module)\s*:\s*)?(?:global::)?(?:System\.Diagnostics\.CodeAnalysis\.)?(?<kind>Unconditional)?SuppressMessage(?:Attribute)?\s*\((?<args>(?:[^()"]|"(?:\\.|[^"\\])*"|\([^()]*\))+)\)\]'
$leadingAttrAndWsPattern = '^(?:\s|\[(?:[^\]"]|"(?:\\.|[^"\\])*")*\])*'
$typeDeclPrefixPattern = '^(?:(?:public|internal|protected|private|file|sealed|abstract|static|partial|readonly|ref|unsafe|new)\s+)*(?:record\s+struct|record\s+class|class|struct|record|interface|enum|delegate)\b'

foreach ($cs in $srcCsFiles) {
    $csRawText = [System.IO.File]::ReadAllText($cs.FullName, [System.Text.Encoding]::UTF8)
    $csLines = $csRawText -split "`r?`n"
    for ($idx = 0; $idx -lt $csLines.Count; $idx++) {
        if ($csLines[$idx] -match '^\s*#\s*pragma\s+warning\s+disable\s+(.+)$') {
            $bad = Find-ProhibitedCodesInString ($Matches[1] -replace '//.*$', '')
            if ($bad.Count -gt 0) {
                Add-Violation "Prohibited '#pragma warning disable $($bad -join ', ')' in $($cs.FullName):$($idx + 1)"
                $noWarnViolations++
            }
        }
    }

    $csNoComments = Strip-CSharpCommentsOnly $csRawText
    $smMatches = [regex]::Matches($csNoComments, $smPattern)
    foreach ($sm in $smMatches) {
        $isAssemblyOrModule = $sm.Groups['target'].Success
        $isUnconditional = $sm.Groups['kind'].Success
        $attrName = if ($isUnconditional) { "UnconditionalSuppressMessage" } else { "SuppressMessage" }
        $argsText = $sm.Groups['args'].Value
        if ($isAssemblyOrModule) {
            Add-Violation "Prohibited assembly/module-level [$attrName] in $($cs.FullName)"
            $noWarnViolations++
            continue
        }

        $codeMatch = [regex]::Match($argsText, '\b((?:CS|CA|IL|IDE|SYSLIB|NU)\d{4})\b', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
        $diagCode = if ($codeMatch.Success) { $codeMatch.Groups[1].Value.ToUpperInvariant() } else { "" }
        $justMatch = [regex]::Match($argsText, 'Justification\s*=\s*@?"([^"]*)"')
        $hasValidJustification = $justMatch.Success -and (-not [string]::IsNullOrWhiteSpace($justMatch.Groups[1].Value))

        if ($isUnconditional) {
            $isAotTrimCode = ($diagCode -match '^IL(\d{4})$') -and (([int]$Matches[1] -ge 2026 -and [int]$Matches[1] -le 2121) -or ([int]$Matches[1] -ge 3050 -and [int]$Matches[1] -le 3056))
            if (-not $isAotTrimCode) {
                Add-Violation "Prohibited [UnconditionalSuppressMessage] for non-AOT/Trimming diagnostic '$diagCode' in $($cs.FullName)"
                $noWarnViolations++
                continue
            }
            $afterAttr = $csNoComments.Substring($sm.Index + $sm.Length)
            $targetDecl = [regex]::Replace($afterAttr, $leadingAttrAndWsPattern, '')
            if ($targetDecl -cmatch $typeDeclPrefixPattern) {
                Add-Violation "Prohibited type/class-level [UnconditionalSuppressMessage] for '$diagCode' in $($cs.FullName) (must be member-scoped)"
                $noWarnViolations++
                continue
            }
            if (-not $hasValidJustification) {
                Add-Violation "Unjustified [UnconditionalSuppressMessage] for '$diagCode' in $($cs.FullName) (non-empty Justification required)"
                $noWarnViolations++
            }
        } elseif ($diagCode -and ($prohibitedCodes.Contains($diagCode) -or $diagCode -ieq 'CA1305')) {
            Add-Violation "Prohibited [SuppressMessage] for '$diagCode' in $($cs.FullName) (forbidden even with Justification)"
            $noWarnViolations++
        }
    }
}

if (-not (Test-Path $editorConfigPath)) {
    Add-Violation "Missing .editorconfig at repository root."
    $noWarnViolations++
} else {
    $ecLines = Get-Content $editorConfigPath -Encoding UTF8
    $currentSection = ""
    for ($idx = 0; $idx -lt $ecLines.Count; $idx++) {
        $ecTrim = $ecLines[$idx].Trim()
        if ($ecTrim -match '^\[.*\]$') {
            $currentSection = $ecTrim
            continue
        }
        $secLower = $currentSection.ToLowerInvariant()
        $appliesToSrc = ($secLower -match 'src[/\\]') -or ($secLower -notmatch '(test|benchmark|sample|playground)')
        if ($ecTrim -match '^dotnet_diagnostic\.([A-Za-z0-9]+)\.severity\s*=\s*(\S+)') {
            $diagId = $Matches[1]
            $sevVal = $Matches[2].Trim().ToLowerInvariant()
            $isNativeInteropNaming = ($secLower -match 'interop') -and ($diagId -ieq 'CA1707' -or $diagId -ieq 'IDE1006')
            if ($appliesToSrc -and (-not $isNativeInteropNaming)) {
                if ($sevVal -eq 'none' -and ($prohibitedCodes.Contains($diagId) -or $diagId -ieq 'CA1305')) {
                    Add-Violation "Prohibited .editorconfig suppression '$diagId = none' in section '$currentSection' ($($editorConfigPath):$($idx + 1))"
                    $noWarnViolations++
                }
                if (($diagId -ieq 'CS0618' -or $diagId -ieq 'CS0619') -and $sevVal -ne 'error') {
                    Add-Violation "Prohibited .editorconfig weakening '$diagId = $sevVal' (must be error) in section '$currentSection' ($($editorConfigPath):$($idx + 1))"
                    $noWarnViolations++
                }
            }
        }
    }
}
if ($noWarnViolations -eq 0) { Write-Host "  [OK] Zero prohibited <NoWarn>, #pragma, [SuppressMessage], or .editorconfig suppressions in src/." -ForegroundColor Green }

# ------------------------------------------------------------------------------
# [7/11] PackageProjectUrl, icon.png, GitHub identity, support email & zero local NuGet feeds (Rule 5)
# ------------------------------------------------------------------------------
Write-Host "`n[7/11] Checking PackageProjectUrl, icon.png, GitHub links, support email & NuGet feeds..." -ForegroundColor Yellow
$metaErrors = 0

if (-not $isConsumerApp) {
    $iconPath = Join-Path $targetRoot "icon.png"
    if (-not (Test-Path $iconPath)) {
        Add-Violation "icon.png missing from repository root."
        $metaErrors++
    }

    if (Test-Path $propsPath) {
        $hasValidRepoProjectUrl = $propsContent -match ("<PackageProjectUrl>\s*" + [regex]::Escape($expectedProjectUrl) + "\s*</PackageProjectUrl>")

        foreach ($proj in $srcProjects) {
            $projRaw = [System.IO.File]::ReadAllText($proj.FullName, [System.Text.Encoding]::UTF8)
            $projUrlMatch = [regex]::Match($projRaw, '<PackageProjectUrl>\s*([^<]+?)\s*</PackageProjectUrl>')
            if ($projUrlMatch.Success) {
                $actualUrl = $projUrlMatch.Groups[1].Value.Trim().TrimEnd('/')
                $validUrls = @($expectedProjectUrl)
                if ($repoName -ieq "dotnet-outbox" -and ($proj.BaseName -like "EricksonLopez.Outbox*" -or $proj.BaseName -like "EricksonLopez.Inbox*")) {
                    $validUrls = @("https://ericksonlopez.dev/outbox")
                } elseif ($repoName -ieq "dotnet-mediator" -and ($proj.BaseName -like "EricksonLopez.Mediator*" -or $proj.BaseName -eq "EricksonLopez.Validation")) {
                    $validUrls = @("https://ericksonlopez.dev/mediator")
                }
                if ($validUrls -notcontains $actualUrl) {
                    Add-Violation "Invalid PackageProjectUrl '$actualUrl' in $($proj.Name) (expected $($validUrls -join ' or '))."
                    $metaErrors++
                }
            } elseif (-not $hasValidRepoProjectUrl) {
                Add-Violation "Missing PackageProjectUrl '$expectedProjectUrl' in Directory.Build.props or $($proj.Name)."
                $metaErrors++
            }
        }
    }
}

# Reject ./local-packages, nupkgs folders, committed .nupkg/.snupkg, and local feeds in nuget.config/NuGet.Config
if (Test-Path (Join-Path $targetRoot "local-packages")) {
    Add-Violation "Prohibited './local-packages' directory detected in $repoName."
    $metaErrors++
}
if (Test-Path (Join-Path $targetRoot "nupkgs")) {
    Add-Violation "Prohibited './nupkgs' directory detected in $repoName."
    $metaErrors++
}
$committedPackages = Get-ChildItem -Path $targetRoot -Recurse -Include "*.nupkg", "*.snupkg" -File -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch $excludedDirPattern }
foreach ($cp in $committedPackages) {
    Add-Violation "Committed package artifact prohibited in repo: $($cp.FullName)"
    $metaErrors++
}
$nugetConfigs = Get-ChildItem -Path $targetRoot -Recurse -Include "nuget.config", "NuGet.Config" -File -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch $excludedDirPattern }
$rootNugetConfigs = @(Get-ChildItem -Path $targetRoot -Depth 0 -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -ieq "nuget.config" })
if ($rootNugetConfigs.Count -eq 0) {
    Add-Violation "Missing root NuGet.Config in $repoName (hermetic nuget.org-only configuration is mandatory)."
    $metaErrors++
}
foreach ($nc in $nugetConfigs) {
    try {
        [xml]$ncXml = [System.IO.File]::ReadAllText($nc.FullName, [System.Text.Encoding]::UTF8)
        $hasClearSources = $null -ne $ncXml.SelectSingleNode("//configuration/packageSources/clear")
        $hasClearMapping = $null -ne $ncXml.SelectSingleNode("//configuration/packageSourceMapping/clear")
        $hasClearFallback = $null -ne $ncXml.SelectSingleNode("//configuration/fallbackPackageFolders/clear")
        if (-not $hasClearSources -or -not $hasClearMapping -or -not $hasClearFallback) {
            Add-Violation "Non-hermetic NuGet config in $($nc.FullName): must include <clear /> in packageSources, packageSourceMapping, and fallbackPackageFolders."
            $metaErrors++
        }
        $sources = $ncXml.SelectNodes("//packageSources/add")
        foreach ($srcNode in $sources) {
            $srcKey = [string]$srcNode.GetAttribute("key")
            $srcVal = [string]$srcNode.GetAttribute("value")
            if ($srcKey -match 'local-packages' -or $srcVal -ne 'https://api.nuget.org/v3/index.json') {
                Add-Violation "Prohibited local or non-nuget.org NuGet source ('$srcKey'='$srcVal') in $($nc.FullName)"
                $metaErrors++
            }
        }
    } catch {
        Add-Violation "Failed to parse NuGet config XML in $($nc.FullName): $_"
        $metaErrors++
    }
}

$urlFiles = Get-ChildItem -Path $targetRoot -Recurse -Include "*.cs", "*.md", "*.props", "*.targets", "*.csproj" -File -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch $excludedDirPattern }
foreach ($uf in $urlFiles) {
    $uRaw = [System.IO.File]::ReadAllText($uf.FullName, [System.Text.Encoding]::UTF8)
    if ($uRaw -match 'github\.com/ericksonlopez/') {
        Add-Violation "Incorrect GitHub org URL (must be ericksonlopezf) in $($uf.FullName)"
        $metaErrors++
    }
}
$emailCheckFiles = Get-ChildItem -Path $targetRoot -Recurse -Include "*.md", "*.props", "*.targets", "*.csproj" -File -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch $excludedDirPattern }
foreach ($ef in $emailCheckFiles) {
    $eRaw = [System.IO.File]::ReadAllText($ef.FullName, [System.Text.Encoding]::UTF8)
    if ($eRaw -match '(security@ericksonlopez\.dev|support@ericksonlopez\.dev|dev@ericksonlopez\.dev|contact@ericksonlopez\.dev|enterprise@ericksonlopez\.dev|ericksonlopez\.dev@gmail\.com)') {
        Add-Violation "Legacy contact email detected (must be ericksonlopezf@gmail.com) in $($ef.FullName)"
        $metaErrors++
    }
}
if ($metaErrors -eq 0) { Write-Host "  [OK] PackageProjectUrl, icon.png, GitHub identity, email, and NuGet feeds verified." -ForegroundColor Green }

# ------------------------------------------------------------------------------
# [8/11] Zero Spanish Text in .NET Code & Docs (Rule 5)
# ------------------------------------------------------------------------------
Write-Host "`n[8/11] Checking zero Spanish text in .NET code and documentation..." -ForegroundColor Yellow
$spanishErrors = 0
$spanishKeywordRegex = '(?i)\b(c\u00F3digo|pruebas|implementaci\u00F3n|configuraci\u00F3n|validaci\u00F3n|repositorio|seguridad|licencia|ejemplo|versi\u00F3n|pendiente|obligatorio|archivo|m\u00E9todo|clase|excepci\u00F3n|par\u00E1metro|devuelve|mediante|despu\u00E9s|tambi\u00E9n|adem\u00E1s|\u00FAnicamente|prohibido|asegurar|verificar|compilaci\u00F3n)\b|[\u00BF\u00A1]'

$englishTextFiles = Get-ChildItem -Path $targetRoot -Recurse -Include "*.cs", "*.md", "*.json" -File -ErrorAction SilentlyContinue |
    Where-Object {
        $_.FullName -notmatch $excludedDirPattern -and
        $_.FullName -notmatch $historicalAuditPattern -and
        $_.Name -ne "IsoCountry.cs" -and
        $_.Name -ne "packages.lock.json" -and
        $_.Name -notmatch '^(AUDIT|MEGA-AUDIT)\.md$'
    }
foreach ($etf in $englishTextFiles) {
    $content = [System.IO.File]::ReadAllText($etf.FullName, [System.Text.Encoding]::UTF8)
    if ($content -match $spanishKeywordRegex) {
        Add-Violation "Spanish text detected ('$($Matches[0])') in $($etf.FullName)"
        $spanishErrors++
    }
}
if ($spanishErrors -eq 0) { Write-Host "  [OK] Zero Spanish text detected in .NET code and documentation." -ForegroundColor Green }

# ------------------------------------------------------------------------------
# [9/11] Markdown Relative Link Integrity & Case-Sensitivity (Rule 5)
# ------------------------------------------------------------------------------
Write-Host "`n[9/11] Checking Markdown relative link integrity and case-sensitivity..." -ForegroundColor Yellow
$brokenLinks = 0
$allMdFiles = Get-ChildItem -Path $targetRoot -Recurse -Filter "*.md" -File -ErrorAction SilentlyContinue |
    Where-Object {
        $_.FullName -notmatch $excludedDirPattern -and
        $_.FullName -notmatch $historicalAuditPattern -and
        $_.Name -notmatch '^(AUDIT|MEGA-AUDIT)\.md$'
    }

foreach ($md in $allMdFiles) {
    $rawMd = [System.IO.File]::ReadAllText($md.FullName, [System.Text.Encoding]::UTF8)
    if ([string]::IsNullOrEmpty($rawMd)) { continue }
    $noCode = [regex]::Replace($rawMd, '```[\s\S]*?```|`[^`]+`', '')
    $links = [regex]::Matches($noCode, '(?<!!)\[[^\]]+\]\(([^)\s]+)(?:\s+"[^"]*")?\)')
    $mdDir = Split-Path $md.FullName -Parent
    foreach ($match in $links) {
        $target = $match.Groups[1].Value.Trim()
        if ($target -match '^(https?://|mailto:|tel:|#)') { continue }
        $targetPath = ($target.Split('#')[0]).Split('?')[0]
        if ([string]::IsNullOrWhiteSpace($targetPath)) { continue }
        if (-not (Test-CaseSensitiveRelativePath -BaseDir $mdDir -RelativePath $targetPath)) {
            Add-Violation "Broken or case-mismatched Markdown link '$target' in $($md.FullName)"
            $brokenLinks++
        }
    }
}
if ($brokenLinks -eq 0) { Write-Host "  [OK] All relative Markdown links exist with exact case match." -ForegroundColor Green }

# ------------------------------------------------------------------------------
# [10/11] Stryker.NET Validation, 4-Point Registration & Threshold Reconciliation (Rule 4)
# ------------------------------------------------------------------------------
if (-not $isConsumerApp) {
    Write-Host "`n[10/11] Checking Stryker.NET configuration, tier thresholds (min $tierMinBreak%), & 4-point registration..." -ForegroundColor Yellow
    $strykerErrors = 0

    $strykerConfigFiles = Get-ChildItem -Path $targetRoot -Recurse -Filter "stryker*.json" -File -ErrorAction SilentlyContinue |
        Where-Object {
            $_.FullName -notmatch $excludedDirPattern -and
            $_.FullName -notmatch $historicalAuditPattern -and
            $_.Name -ne "stryker-config.master.json" -and
            $_.Name -notlike "*mutation-report*.json" -and
            ($_.Name -match '^stryker(-.+)?-config\.json$' -or $_.Name -eq "stryker-config.json")
        }

    $strykerProfiles = Get-ChildItem -Path $targetRoot -Filter "stryker*.json" -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -ne "stryker-config.master.json" -and ($_.Name -match '^stryker(-.+)?-config\.json$' -or $_.Name -eq "stryker-config.json") }

    $logicSrcProjects = @()
    foreach ($sp in $srcProjects) {
        if (-not (Test-ProjectIsPureContractsOnly -CsprojFile $sp)) {
            $logicSrcProjects += $sp
        }
    }

    if ($logicSrcProjects.Count -gt 0 -and (-not $strykerConfigFiles -or $strykerConfigFiles.Count -eq 0)) {
        Add-Violation "Zero Stryker configuration files found for $($logicSrcProjects.Count) executable project(s) in src/."
        $strykerErrors++
    } elseif ($strykerConfigFiles) {
        foreach ($sf in $strykerConfigFiles) {
            $json = Get-Content $sf.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
            $cfg = if ($json.PSObject.Properties['stryker-config']) { $json.'stryker-config' } else { $json }

            if ($cfg.PSObject.Properties['thresholds']) {
                $th = $cfg.thresholds
                if ($th.break -lt $tierMinBreak -or $th.low -lt $th.break -or $th.high -lt $th.low) {
                    Add-Violation "Non-compliant mutation thresholds in $($sf.FullName): high=$($th.high), low=$($th.low), break=$($th.break) (tier minimum break >= $tierMinBreak)."
                    $strykerErrors++
                }
            } else {
                Add-Violation "Missing thresholds block in $($sf.FullName)."
                $strykerErrors++
            }

            if ($cfg.PSObject.Properties['concurrency'] -and $cfg.concurrency -gt 2) {
                Add-Violation "Non-compliant Stryker concurrency in $($sf.FullName): $($cfg.concurrency) (must be <= 2)."
                $strykerErrors++
            }

            if ($cfg.PSObject.Properties['ignore-mutations'] -and $cfg.'ignore-mutations' -and $cfg.'ignore-mutations'.Count -gt 0) {
                Add-Violation "Prohibited ignore-mutations ($($cfg.'ignore-mutations' -join ', ')) in $($sf.FullName)."
                $strykerErrors++
            }

            if ($cfg.PSObject.Properties['ignore-methods'] -and $cfg.'ignore-methods') {
                foreach ($m in $cfg.'ignore-methods') {
                    if ($m -match 'ThrowIf|Exception|Guard|ScrubEphemeralMemory|ZeroMemory|ConfigureGeneratedCodeAnalysis|EnableConcurrentExecution|SuppressFinalize|(?:^|\*)Record') {
                        Add-Violation "Prohibited anti-gaming ignore-methods '$m' in $($sf.FullName)."
                        $strykerErrors++
                    }
                }
            }
        }

        foreach ($proj in $logicSrcProjects) {
            $matched = $false
            foreach ($sf in $strykerProfiles) {
                $rawSf = [System.IO.File]::ReadAllText($sf.FullName, [System.Text.Encoding]::UTF8)
                if ($rawSf -match [regex]::Escape($proj.Name) -or $sf.Name -match [regex]::Escape($proj.BaseName)) {
                    $matched = $true
                    break
                }
            }
            if (-not $matched) {
                Add-Violation "Executable src/ project '$($proj.Name)' has no corresponding Stryker config profile."
                $strykerErrors++
            }
        }

        foreach ($sf in $strykerProfiles) {
            $rawSf = [System.IO.File]::ReadAllText($sf.FullName, [System.Text.Encoding]::UTF8)
            $matchedProj = $false
            foreach ($proj in $srcProjects) {
                if ($rawSf -match [regex]::Escape($proj.Name) -or $sf.Name -match [regex]::Escape($proj.BaseName)) {
                    $matchedProj = $true
                    break
                }
            }
            if (-not $matchedProj) {
                Add-Violation "Orphaned Stryker config profile '$($sf.Name)' matches no project in src/."
                $strykerErrors++
            }
        }
    }

    # 4-point registration check: (1) mutation-testing.yml, (2) detect-affected-projects.ps1, (3) run-stryker.ps1, (4) .config/dotnet-tools.json
    $mutationWfPath = Join-Path $targetRoot ".github\workflows\mutation-testing.yml"
    if (-not (Test-Path $mutationWfPath)) {
        Add-Violation "Missing .github/workflows/mutation-testing.yml."
        $strykerErrors++
    } elseif ($strykerProfiles) {
        $wfContent = [System.IO.File]::ReadAllText($mutationWfPath, [System.Text.Encoding]::UTF8)
        if ($wfContent -match '--concurrency\s*[:=\s]\s*([3-9]|\d{2,})') {
            Add-Violation "Mutation workflow overrides concurrency > 2."
            $strykerErrors++
        }
        foreach ($sf in $strykerProfiles) {
            $pkgIdent = if ($sf.Name -match '^stryker-(.+)-config\.json$') { $Matches[1] } else { $sf.Name }
            if ($wfContent -notmatch [regex]::Escape($sf.Name) -and $wfContent -notmatch "(?i)name:\s*$pkgIdent" -and $wfContent -notmatch "(?i)working-dir:.*$pkgIdent") {
                Add-Violation "Stryker config '$($sf.Name)' missing from .github/workflows/mutation-testing.yml."
                $strykerErrors++
            }
        }
    }

    $detectAffectedPath = Join-Path $targetRoot "scripts\detect-affected-projects.ps1"
    if (-not (Test-Path $detectAffectedPath)) {
        Add-Violation "Missing scripts/detect-affected-projects.ps1 (4-point Stryker registration)."
        $strykerErrors++
    } elseif ($strykerProfiles) {
        $detectContent = [System.IO.File]::ReadAllText($detectAffectedPath, [System.Text.Encoding]::UTF8)
        foreach ($sf in $strykerProfiles) {
            if ($detectContent -notmatch [regex]::Escape($sf.Name)) {
                Add-Violation "Stryker config '$($sf.Name)' missing from scripts/detect-affected-projects.ps1."
                $strykerErrors++
            }
        }
    }

    $runStrykerPath = Join-Path $targetRoot "scripts\run-stryker.ps1"
    if (-not (Test-Path $runStrykerPath)) {
        Add-Violation "Missing scripts/run-stryker.ps1 (4-point Stryker registration)."
        $strykerErrors++
    } elseif ($strykerProfiles) {
        $runContent = [System.IO.File]::ReadAllText($runStrykerPath, [System.Text.Encoding]::UTF8)
        if ($runContent -match '--concurrency\s*[:=\s]\s*([3-9]|\d{2,})') {
            Add-Violation "scripts/run-stryker.ps1 overrides concurrency > 2."
            $strykerErrors++
        }
        foreach ($sf in $strykerProfiles) {
            if ($runContent -notmatch [regex]::Escape($sf.Name)) {
                Add-Violation "Stryker config '$($sf.Name)' missing from scripts/run-stryker.ps1."
                $strykerErrors++
            }
        }
    }

    $dotnetToolsPath = Join-Path $targetRoot ".config\dotnet-tools.json"
    if (-not (Test-Path $dotnetToolsPath)) {
        Add-Violation "Missing .config/dotnet-tools.json (4-point Stryker registration)."
        $strykerErrors++
    } else {
        $toolsRaw = [System.IO.File]::ReadAllText($dotnetToolsPath, [System.Text.Encoding]::UTF8)
        if ($toolsRaw -notmatch '"dotnet-stryker"') {
            Add-Violation ".config/dotnet-tools.json does not register 'dotnet-stryker'."
            $strykerErrors++
        }
    }

    if ($strykerErrors -eq 0) { Write-Host "  [OK] Stryker configs, thresholds (min $tierMinBreak%), and 4-point registration verified." -ForegroundColor Green }
}

# ------------------------------------------------------------------------------
# [11/11] SourceLink, README Parity, Test Symmetry, CHANGELOG/Release Please, Workflows SHA-40 & PS Syntax
# ------------------------------------------------------------------------------
Write-Host "`n[11/11] Checking SourceLink, README parity, test symmetry, CHANGELOG/Release Please, Workflows SHA-40 & PS syntax..." -ForegroundColor Yellow
$finalGateErrors = 0

if (-not $isConsumerApp) {
    $pkgPropsPath = Join-Path $targetRoot "Directory.Packages.props"
    if (-not (Test-Path $pkgPropsPath)) {
        Add-Violation "Missing Directory.Packages.props."
        $finalGateErrors++
    } else {
        $pkgContent = [System.IO.File]::ReadAllText($pkgPropsPath, [System.Text.Encoding]::UTF8)
        if ($pkgContent -notmatch 'PackageVersion\s+Include="Microsoft\.SourceLink\.GitHub"') {
            Add-Violation "Directory.Packages.props missing Microsoft.SourceLink.GitHub."
            $finalGateErrors++
        }
    }

    $readmePath = Join-Path $targetRoot "README.md"
    if (-not (Test-Path $readmePath)) {
        Add-Violation "Missing README.md in repository root."
        $finalGateErrors++
    } else {
        $readmeContent = [System.IO.File]::ReadAllText($readmePath, [System.Text.Encoding]::UTF8)
        foreach ($proj in $srcProjects) {
            $escapedBase = [regex]::Escape($proj.BaseName)
            $isDocumented = ($readmeContent -match ('\|\s*`?' + $escapedBase + '`?\s*\|')) -or
                            ($readmeContent -match ('\[`?' + $escapedBase + '`?\]')) -or
                            ($readmeContent -match "/packages/$escapedBase")
            if (-not $isDocumented) {
                Add-Violation "Project '$($proj.Name)' missing from README.md packages table."
                $finalGateErrors++
            }
        }
    }
}

$testsDir = Join-Path $targetRoot "tests"
$allTestProjs = @()
$testProjectReferences = @{}
if (Test-Path $testsDir) {
    $allTestProjs = Get-ChildItem -Path $testsDir -Recurse -Filter "*.csproj" -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
    foreach ($tp in $allTestProjs) {
        $tContent = [System.IO.File]::ReadAllText($tp.FullName, [System.Text.Encoding]::UTF8)
        foreach ($m in [regex]::Matches($tContent, '<ProjectReference\s+Include="([^"]+)"')) {
            $refFile = Split-Path $m.Groups[1].Value.Replace('\', '/') -Leaf
            $testProjectReferences[$refFile] = $true
        }
    }
}
foreach ($proj in $srcProjects) {
    $baseName = $proj.BaseName
    $hasNamedTest = ($allTestProjs | Where-Object { $_.BaseName -match "^$([regex]::Escape($baseName))(\..+)?Tests?$" -or $_.BaseName -like "*$baseName*" }) -ne $null
    $hasReference = $testProjectReferences.ContainsKey($proj.Name)
    if (-not $hasNamedTest -and -not $hasReference) {
        Add-Violation "Project '$($proj.Name)' has no corresponding test suite in tests/."
        $finalGateErrors++
    }
}

# CHANGELOG.md governance & <VersionPrefix> parity
$versionPrefix = ""
if ($propsContent -match '<VersionPrefix>\s*([^<]+?)\s*</VersionPrefix>') {
    $versionPrefix = $Matches[1].Trim()
} elseif ($propsContent -match '<Version>\s*([^<]+?)\s*</Version>') {
    $versionPrefix = $Matches[1].Trim()
}

$changelogExact = Get-ChildItem -Path $targetRoot -Depth 0 -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -ceq "CHANGELOG.md" } | Select-Object -First 1
if (-not $changelogExact) {
    Add-Violation "Missing uppercase CHANGELOG.md in repository root."
    $finalGateErrors++
} else {
    $clRaw = [System.IO.File]::ReadAllText($changelogExact.FullName, [System.Text.Encoding]::UTF8)
    if ($clRaw -notmatch '(?m)^#\s+Changelog\s*$') {
        Add-Violation "CHANGELOG.md must declare '# Changelog' H1 heading."
        $finalGateErrors++
    }
    if ($clRaw -notmatch 'keepachangelog\.com/en/1\.1\.0/' -or $clRaw -notmatch 'semver\.org/spec/v2\.0\.0\.html') {
        Add-Violation "CHANGELOG.md must reference Keep a Changelog 1.1.0 and SemVer 2.0.0."
        $finalGateErrors++
    }

    $h2Matches = [regex]::Matches($clRaw, '(?m)^##\s+([^\r\n]+)$')
    $hasUnreleasedOrCandidate = $false
    $hasCandidateVersionInChangelog = $false
    $isCandidateUnreleased = $false
    foreach ($hm in $h2Matches) {
        $h2Text = $hm.Groups[1].Value.Trim()
        if ($h2Text -match '^\[Unreleased\]$') {
            $hasUnreleasedOrCandidate = $true
        } elseif ($h2Text -match '^\[([0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?)\]\s+-\s+(.+)$') {
            $verTok = $Matches[1].Trim()
            $dateTok = $Matches[2].Trim()
            if ($dateTok -ceq "Unreleased") {
                $hasUnreleasedOrCandidate = $true
                if ($versionPrefix -and ($verTok -ceq $versionPrefix)) {
                    $hasCandidateVersionInChangelog = $true
                    $isCandidateUnreleased = $true
                }
            } elseif ($dateTok -cmatch '^\d{4}-\d{2}-\d{2}$') {
                if ($versionPrefix -and ($verTok -ceq $versionPrefix)) {
                    $hasCandidateVersionInChangelog = $true
                }
            } else {
                Add-Violation "Non-ISO release date or em-dash separator in CHANGELOG.md heading '## $h2Text' (expected 'YYYY-MM-DD' or 'Unreleased')."
                $finalGateErrors++
            }
        } elseif ($h2Text -match '^\[') {
            Add-Violation "Malformed version heading '## $h2Text' in CHANGELOG.md."
            $finalGateErrors++
        }
    }
    if (-not $hasUnreleasedOrCandidate) {
        Add-Violation "CHANGELOG.md missing '## [Unreleased]' or '## [<VersionPrefix>] - Unreleased' section."
        $finalGateErrors++
    }
    if ($versionPrefix -and (-not $hasCandidateVersionInChangelog)) {
        Add-Violation "CHANGELOG.md lacks heading matching <VersionPrefix>$versionPrefix</VersionPrefix>."
        $finalGateErrors++
    }

    # Check unreleased slice for speculative phrases
    if ($h2Matches.Count -gt 0) {
        $firstH2 = $h2Matches[0]
        $firstTitle = $firstH2.Groups[1].Value.Trim()
        if ($firstTitle -match 'Unreleased') {
            $sliceStart = $firstH2.Index + $firstH2.Length
            $sliceEnd = if ($h2Matches.Count -gt 1) { $h2Matches[1].Index } else { $clRaw.Length }
            $unreleasedBody = $clRaw.Substring($sliceStart, $sliceEnd - $sliceStart)
            if ($unreleasedBody -match '(?i)\b(will be|planned for|to be determined|TBD|TODO|future release|coming soon|roadmap item)\b') {
                Add-Violation "Speculative language '$($Matches[0])' detected in unreleased section of CHANGELOG.md."
                $finalGateErrors++
            }
        }
    }

    # Check (a): Permitted H3 headings & Check (b): BC-* 5-bullet schema + migration-v{Major}.md
    $allowedH3Unreleased = @("Breaking Changes", "Added", "Changed", "Removed", "Fixed", "Security")
    $allowedH3Historical = @("Breaking Changes", "Added", "Changed", "Removed", "Fixed", "Security", "Deprecated")
    $requiredBcBullets = @("Component", "Previous State", "Current State", "Impact", "Migration")
    $currentMajorNum = if ($versionPrefix -match '^(\d+)\.') { [int]$Matches[1] } else { 0 }
    $checkedMigrationMajors = @{}

    $clLines = $clRaw -split "`r?`n"
    $clInFence = $false
    $curH2 = ""
    $curSectionKind = "unreleased"
    $curSectionMajor = 0
    $inBreakingChanges = $false
    $li = 0
    while ($li -lt $clLines.Count) {
        $clLine = $clLines[$li]
        if ($clLine -match '^\s*```') {
            $clInFence = -not $clInFence
            $li++
            continue
        }
        if ($clInFence) {
            $li++
            continue
        }
        if ($clLine -match '^##\s+([^\r\n]+)$') {
            $curH2 = $Matches[1].Trim()
            $inBreakingChanges = $false
            if ($curH2 -match '^\[Unreleased\]$' -or $curH2 -match '-\s+Unreleased$') {
                $curSectionKind = "unreleased"
            } else {
                $curSectionKind = "published"
            }
            if ($curH2 -match '^\[(\d+)\.\d+\.\d+') {
                $curSectionMajor = [int]$Matches[1]
            } else {
                $curSectionMajor = 0
            }
            $li++
            continue
        }
        if ($clLine -match '^###\s+(.+?)\s*$') {
            $h3Title = $Matches[1].Trim()
            $allowedH3 = if ($curSectionKind -eq "unreleased") { $allowedH3Unreleased } else { $allowedH3Historical }
            if ($allowedH3 -notcontains $h3Title) {
                Add-Violation "Prohibited CHANGELOG.md H3 heading '### $h3Title' in section '$curH2'."
                $finalGateErrors++
            }
            $inBreakingChanges = ($h3Title -ceq "Breaking Changes")
            $li++
            continue
        }
        if ($inBreakingChanges -and $clLine -match '^\s*-\s+\*\*(BC-[^*]+)\*\*') {
            $bcTitle = $Matches[1]
            $bcBlockLines = New-Object 'System.Collections.Generic.List[string]'
            $bj = $li + 1
            $bcFence = $false
            while ($bj -lt $clLines.Count) {
                $bLine = $clLines[$bj]
                if ($bLine -match '^\s*```') {
                    $bcFence = -not $bcFence
                    $bcBlockLines.Add($bLine)
                    $bj++
                    continue
                }
                if (-not $bcFence -and ($bLine -match '^#{1,3}\s+' -or $bLine -match '^\s*-\s+\*\*BC-')) {
                    break
                }
                $bcBlockLines.Add($bLine)
                $bj++
            }
            $bcBlockText = $bcBlockLines -join "`n"
            $missingBullets = @()
            foreach ($rb in $requiredBcBullets) {
                if ($bcBlockText -notmatch "(?m)^\s*-\s+\*\*$([regex]::Escape($rb))\b") {
                    $missingBullets += $rb
                }
            }
            if ($missingBullets.Count -gt 0) {
                Add-Violation "CHANGELOG.md '$bcTitle' missing required BC sub-bullet(s): $($missingBullets -join ', ')."
                $finalGateErrors++
            }
            if (-not $isConsumerApp -and $curSectionMajor -ge 2 -and ($curSectionKind -eq "unreleased" -or $curSectionMajor -eq $currentMajorNum)) {
                if (-not $checkedMigrationMajors.ContainsKey($curSectionMajor)) {
                    $checkedMigrationMajors[$curSectionMajor] = $true
                    $migGuidePath = Join-Path $targetRoot ("docs\migration-v$curSectionMajor.md")
                    if (-not (Test-Path $migGuidePath)) {
                        Add-Violation "Missing migration guide 'docs/migration-v$curSectionMajor.md' required for '$bcTitle' in v$curSectionMajor."
                        $finalGateErrors++
                    }
                }
            }
            $li = $bj
            continue
        }
        $li++
    }
}

# Category A vs Category B Release Please & publish.yml boundaries
$manifestPath = Join-Path $targetRoot ".release-please-manifest.json"
$publishWfPath = Join-Path $targetRoot ".github\workflows\publish.yml"
if (-not $isCategoryB -and -not $isConsumerApp) {
    if (-not (Test-Path $manifestPath)) {
        Add-Violation "Category A repository missing .release-please-manifest.json."
        $finalGateErrors++
    } elseif ($isCandidateUnreleased -and $versionPrefix) {
        try {
            $rpJson = Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($prop in $rpJson.PSObject.Properties) {
                if ([string]$prop.Value -eq $versionPrefix) {
                    Add-Violation ".release-please-manifest.json prematurely advanced to unreleased candidate '$versionPrefix' (must stay at published ContractBaseline)."
                    $finalGateErrors++
                }
            }
        } catch {
            Add-Violation "Invalid JSON in .release-please-manifest.json."
            $finalGateErrors++
        }
    }

    if (-not (Test-Path $publishWfPath)) {
        Add-Violation "Category A repository missing .github/workflows/publish.yml."
        $finalGateErrors++
    } else {
        $pubRaw = [System.IO.File]::ReadAllText($publishWfPath, [System.Text.Encoding]::UTF8)
        if ($pubRaw -notmatch 'verify-compliance\.ps1') {
            Add-Violation "publish.yml must invoke ./scripts/verify-compliance.ps1."
            $finalGateErrors++
        }
        if ($pubRaw -notmatch 'verify-mutation-gate\.js') {
            Add-Violation "publish.yml must invoke scripts/verify-mutation-gate.js."
            $finalGateErrors++
        }
        if ($pubRaw -match 'SNK_KEY') {
            Add-Violation "publish.yml must not depend on external SNK_KEY secret under Standard 2A."
            $finalGateErrors++
        }
        $rootSnks = @(Get-ChildItem -Path $targetRoot -Depth 0 -Filter "*.snk" -File -ErrorAction SilentlyContinue)
        if ($rootSnks.Count -eq 0) {
            Add-Violation "Missing Strong-Name keypair (.snk) in repository root under Standard 2A."
            $finalGateErrors++
        } else {
            foreach ($snk in $rootSnks) {
                $snkBytes = [System.IO.File]::ReadAllBytes($snk.FullName)
                if ($snkBytes.Length -lt 596 -or $snkBytes[0] -ne 0x07 -or $snkBytes[1] -ne 0x02 -or $snkBytes[2] -ne 0x00 -or $snkBytes[3] -ne 0x00) {
                    Add-Violation "$($snk.Name) must be a full PRIVATEKEYBLOB keypair (0x00000207, >= 596 bytes) under Standard 2A."
                    $finalGateErrors++
                }
                if (Test-Path (Join-Path $targetRoot ".git")) {
                    $null = git -C $targetRoot check-ignore -q -- $snk.Name 2>$null
                    if ($LASTEXITCODE -eq 0) {
                        Add-Violation "$($snk.Name) is ignored by .gitignore! Must allow root keypair (!EricksonLopez.snk) under Standard 2A."
                        $finalGateErrors++
                    }
                }
            }
        }
        if ($pubRaw -match 'cancel-in-progress:\s*true') {
            Add-Violation "publish.yml must never set cancel-in-progress: true."
            $finalGateErrors++
        }
    }
} elseif ($isCategoryB) {
    if (Test-Path $manifestPath) {
        Add-Violation "Category B unpublished repository must NOT contain .release-please-manifest.json."
        $finalGateErrors++
    }
    if (Test-Path $publishWfPath) {
        Add-Violation "Category B unpublished repository must NOT contain .github/workflows/publish.yml."
        $finalGateErrors++
    }
}

# repo-compliance.yml and SHA-40 pinning across all .github/workflows/*.yml
$repoComplianceWf = Join-Path $targetRoot ".github\workflows\repo-compliance.yml"
if (-not (Test-Path $repoComplianceWf)) {
    Add-Violation "Missing .github/workflows/repo-compliance.yml."
    $finalGateErrors++
} else {
    $rcRaw = [System.IO.File]::ReadAllText($repoComplianceWf, [System.Text.Encoding]::UTF8)
    if ($rcRaw -notmatch '(?m)^\s*push:' -or $rcRaw -notmatch '(?m)^\s*pull_request:' -or $rcRaw -notmatch '(?m)^\s*workflow_dispatch:') {
        Add-Violation "repo-compliance.yml must trigger on push (main), pull_request (main), and workflow_dispatch."
        $finalGateErrors++
    }
}

$wfDir = Join-Path $targetRoot ".github\workflows"
if (Test-Path $wfDir) {
    $wfFiles = Get-ChildItem -Path (Join-Path $wfDir "*") -Include "*.yml", "*.yaml" -File -ErrorAction SilentlyContinue
    foreach ($wf in $wfFiles) {
        $wfLines = Get-Content $wf.FullName -Encoding UTF8
        for ($wi = 0; $wi -lt $wfLines.Count; $wi++) {
            $wLine = $wfLines[$wi]
            if ($wLine -match '^\s*(?:-\s+)?uses:\s*([^\s#]+)') {
                $usesRef = $Matches[1].Trim()
                if ($usesRef -like "./*" -or $usesRef -like "docker://*") { continue }
                if ($usesRef -notmatch '@[0-9a-f]{40}$') {
                    Add-Violation "Unpinned GitHub Action '$usesRef' (must pin 40-char commit SHA) in $($wf.Name):$($wi + 1)"
                    $finalGateErrors++
                }
            }
        }
        $wfFull = [System.IO.File]::ReadAllText($wf.FullName, [System.Text.Encoding]::UTF8)
        if ($wf.Name -eq "release-please.yml" -and $wfFull -match 'cancel-in-progress:\s*true') {
            Add-Violation "release-please.yml must never set cancel-in-progress: true."
            $finalGateErrors++
        }
        $jobsMatch = [regex]::Match($wfFull, '(?m)^jobs:[ \t]*(?:#.*)?$')
        $wfHead = if ($jobsMatch.Success) { $wfFull.Substring(0, $jobsMatch.Index) } else { $wfFull }
        $hasInlineReadOnly = ($wfHead -match '(?m)^permissions:[ \t]*\{[ \t]*contents:[ \t]*read[ \t]*\}[ \t]*(?:#.*)?$')
        $hasBlockReadOnly = $false
        $permBlockMatch = [regex]::Match($wfHead, '(?m)^permissions:[ \t]*(?:#[^\r\n]*)?\r?\n(?<entries>(?:[ \t]+[^\r\n]*(?:\r?\n|$)|[ \t]*(?:\r?\n|$))*)')
        if ($permBlockMatch.Success) {
            $permLines = @(($permBlockMatch.Groups['entries'].Value -split "`r?`n") |
                ForEach-Object { ($_ -replace '#.*$', '').Trim() } |
                Where-Object { $_ -ne '' })
            if ($permLines.Count -eq 1 -and $permLines[0] -ceq 'contents: read') {
                $hasBlockReadOnly = $true
            }
        }
        if (-not $hasInlineReadOnly -and -not $hasBlockReadOnly) {
            Add-Violation "Workflow $($wf.Name) must declare root 'permissions: contents: read' only before 'jobs:'."
            $finalGateErrors++
        }
    }
}

$scriptsDir = Join-Path $targetRoot "scripts"
if (Test-Path $scriptsDir) {
    $psScripts = Get-ChildItem -Path $scriptsDir -Recurse -Filter "*.ps1" -File -ErrorAction SilentlyContinue
    foreach ($psFile in $psScripts) {
        $tokens = $null
        $parseErrors = $null
        [void][System.Management.Automation.Language.Parser]::ParseFile($psFile.FullName, [ref]$tokens, [ref]$parseErrors)
        if ($parseErrors -and $parseErrors.Count -gt 0) {
            foreach ($pe in $parseErrors) {
                Add-Violation "PowerShell ParseError in $($psFile.Name): $($pe.Message)"
                $finalGateErrors++
            }
        }
    }
}
if ($finalGateErrors -eq 0) { Write-Host "  [OK] SourceLink, README parity, test symmetry, CHANGELOG/Release Please, Workflows SHA-40 & PS syntax verified." -ForegroundColor Green }

Write-Host "`n==================================================" -ForegroundColor Cyan
if ($violations -gt 0) {
    Write-Host "  FAILED: $violations compliance violation(s) detected in $repoName." -ForegroundColor Red
    Write-Host "==================================================" -ForegroundColor Cyan
    exit 1
}
Write-Host "  SUCCESS: 100% Compliance Verified for $repoName (0 violations)." -ForegroundColor Green
Write-Host "==================================================" -ForegroundColor Cyan
exit 0

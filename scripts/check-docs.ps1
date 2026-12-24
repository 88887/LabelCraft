#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Read-only documentation consistency checker for LabelCraft (T2.7-RC1-g).

.DESCRIPTION
    Validates Markdown relative links, heading/HTML anchors, referenced execution
    evidence files, docs/ root hygiene, authoritative ID definitions (REQ, T main
    tasks, UI, TC product main cases, TC-DOC governance cases, lowercase TC
    substeps), range/shorthand expansion, deprecated TC replacement targets, and
    bidirectional RTM traceability, and current task index consistency.

.PARAMETER Root
    Optional repository or isolated documentation root directory.
    Defaults to the parent directory of $PSScriptRoot.
#>
[CmdletBinding()]
param(
    [Parameter()]
    [string]$Root
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Root)) {
    $Root = Split-Path -Parent $PSScriptRoot
}

if (-not (Test-Path -LiteralPath $Root -PathType Container)) {
    [Console]::Error.WriteLine("ERROR: Root directory does not exist: $Root")
    exit 1
}

$RootPath = (Resolve-Path -LiteralPath $Root).Path
$HasRepoSrc = (Test-Path -LiteralPath (Join-Path $RootPath 'src') -PathType Container) -or
              (Test-Path -LiteralPath (Join-Path $RootPath 'LabelCraft.sln') -PathType Leaf)

$errors = [System.Collections.Generic.List[string]]::new()

function Get-RelPath {
    param([string]$FullPath)
    $rel = [System.IO.Path]::GetRelativePath($RootPath, $FullPath)
    return ($rel -replace '\\', '/')
}

function Add-CheckError {
    param(
        [string]$FilePath,
        [int]$LineNumber,
        [string]$Category,
        [string]$Message
    )
    $rel = if ([System.IO.Path]::IsPathRooted($FilePath)) { Get-RelPath $FilePath } else { $FilePath -replace '\\', '/' }
    $loc = if ($LineNumber -gt 0) { "${rel}:${LineNumber}" } else { $rel }
    $errors.Add("[$Category] $loc - $Message")
}

function Read-LinesUtf8 {
    param([string]$Path)
    return [System.IO.File]::ReadAllLines($Path, [System.Text.UTF8Encoding]::new($false))
}

function Strip-InlineCode {
    param([string]$Line)
    return [regex]::Replace($Line, '`[^`]*`', '')
}

function ConvertTo-GfmSlug {
    param([string]$HeadingText)
    $text = $HeadingText.Trim()
    $text = [regex]::Replace($text, '\s+#+\s*$', '')
    $text = [regex]::Replace($text, '!\[([^\]]*)\]\([^)]*\)', '$1')
    $text = [regex]::Replace($text, '\[([^\]]*)\]\([^)]*\)', '$1')
    $text = [regex]::Replace($text, '<[^>]+>', '')
    $text = $text -replace '[`*_~]', ''
    $text = $text.ToLowerInvariant()
    $sb = [System.Text.StringBuilder]::new()
    foreach ($ch in $text.ToCharArray()) {
        if ([char]::IsLetterOrDigit($ch) -or $ch -eq '-' -or $ch -eq '_') {
            [void]$sb.Append($ch)
        }
        elseif ($ch -eq ' ') {
            [void]$sb.Append('-')
        }
    }
    return $sb.ToString()
}

$anchorCache = @{}
function Get-FileAnchors {
    param([string]$MdFilePath)
    $key = $MdFilePath.ToLowerInvariant()
    if ($anchorCache.ContainsKey($key)) {
        return $anchorCache[$key]
    }
    $anchors = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $slugCounts = @{}
    $lines = Read-LinesUtf8 $MdFilePath
    $inFence = $false
    $fenceChar = ''
    foreach ($line in $lines) {
        if ($line -match '^\s*(`{3,}|~{3,})') {
            $fc = $Matches[1][0]
            if (-not $inFence) {
                $inFence = $true
                $fenceChar = $fc
            }
            elseif ($fc -eq $fenceChar) {
                $inFence = $false
            }
            continue
        }
        if ($inFence) { continue }

        foreach ($m in [regex]::Matches($line, '<a\s+[^>]*(?:id|name)\s*=\s*["'']([^"'']+)["'']', 'IgnoreCase')) {
            [void]$anchors.Add($m.Groups[1].Value.Trim())
        }
        foreach ($m in [regex]::Matches($line, '\{#([A-Za-z0-9_-]+)\}')) {
            [void]$anchors.Add($m.Groups[1].Value.Trim())
        }
        if ($line -match '^\s{0,3}#{1,6}\s+(.+)$') {
            $rawHeading = $Matches[1]
            $rawHeading = [regex]::Replace($rawHeading, '\s*\{#[A-Za-z0-9_-]+\}\s*$', '')
            $slug = ConvertTo-GfmSlug $rawHeading
            if ($slug.Length -gt 0) {
                if ($slugCounts.ContainsKey($slug)) {
                    $slugCounts[$slug]++
                    [void]$anchors.Add("$slug-$($slugCounts[$slug])")
                }
                else {
                    $slugCounts[$slug] = 0
                    [void]$anchors.Add($slug)
                }
            }
        }
    }
    $anchorCache[$key] = $anchors
    return $anchors
}

function Expand-NumberRange {
    param(
        [string]$Prefix,
        [string]$StartStr,
        [string]$EndStr
    )
    $result = [System.Collections.Generic.List[string]]::new()
    $startNum = [int]$StartStr
    $endNum = [int]$EndStr
    $width = $StartStr.Length
    if ($endNum -lt $startNum) {
        return $result
    }
    for ($n = $startNum; $n -le $endNum; $n++) {
        $result.Add($Prefix + $n.ToString().PadLeft($width, '0'))
    }
    return $result
}

function Extract-TcRefs {
    param([string]$Text)
    $ids = [System.Collections.Generic.List[string]]::new()
    $clean = $Text -replace '`', ''
    # Match chains starting with TC-<MOD>-<NN>[a-z]? and optional continuations separated by , 、 / ~
    $chainPattern = '(?<![A-Za-z0-9-])TC-([A-Z0-9]+)-(\d+)([a-z]?)(?:\s*[~～]\s*(?:TC-([A-Z0-9]+)-)?(\d+))?(?:(?:\s*[,，、/]\s*)(?:TC-([A-Z0-9]+)-(\d+)([a-z]?)(?:\s*[~～]\s*(?:TC-([A-Z0-9]+)-)?(\d+))?|(\d+)([a-z]?)(?:\s*[~～]\s*(\d+))?))*'
    foreach ($cm in [regex]::Matches($clean, $chainPattern)) {
        $chain = $cm.Value
        $currentPrefix = ''
        $parts = [regex]::Split($chain, '\s*[,，、/]\s*')
        foreach ($part in $parts) {
            $p = $part.Trim()
            if ($p -match '^TC-([A-Z0-9]+)-(\d+)([a-z]?)\s*[~～]\s*(?:TC-([A-Z0-9]+)-)?(\d+)$') {
                $mod = $Matches[1]
                $startStr = $Matches[2]
                $endMod = $Matches[4]
                $endStr = $Matches[5]
                $currentPrefix = "TC-$mod-"
                if (-not [string]::IsNullOrEmpty($endMod) -and $endMod -ne $mod) {
                    $ids.Add("TC-$mod-$startStr")
                    $ids.Add("TC-$endMod-$endStr")
                }
                else {
                    foreach ($x in (Expand-NumberRange -Prefix $currentPrefix -StartStr $startStr -EndStr $endStr)) {
                        $ids.Add($x)
                    }
                }
            }
            elseif ($p -match '^TC-([A-Z0-9]+)-(\d+)([a-z]?)$') {
                $currentPrefix = "TC-$($Matches[1])-"
                $ids.Add("TC-$($Matches[1])-$($Matches[2])$($Matches[3])")
            }
            elseif ($currentPrefix -and $p -match '^(\d+)\s*[~～]\s*(\d+)$') {
                foreach ($x in (Expand-NumberRange -Prefix $currentPrefix -StartStr $Matches[1] -EndStr $Matches[2])) {
                    $ids.Add($x)
                }
            }
            elseif ($currentPrefix -and $p -match '^(\d+)([a-z]?)$') {
                $ids.Add("$currentPrefix$($Matches[1])$($Matches[2])")
            }
        }
    }
    return $ids
}

function Extract-ReqRefs {
    param(
        [string]$Text,
        [string[]]$KnownCategories = @()
    )
    $ids = [System.Collections.Generic.List[string]]::new()
    $clean = $Text -replace '`', ''
    $catAlt = if ($KnownCategories.Count -gt 0) { ($KnownCategories | Sort-Object -Unique) -join '|' } else { '[A-Z]{2,}' }
    $chainPattern = "(?<![A-Za-z0-9-])(?:REQ-([A-Z]+)-|($catAlt)-)(\d+)(?:\s*[~～]\s*(?:REQ-([A-Z]+)-)?(\d+))?(?:(?:\s*[,，、/]\s*)(?:REQ-([A-Z]+)-(\d+)(?:\s*[~～]\s*(?:REQ-([A-Z]+)-)?(\d+))?|($catAlt)-(\d+)(?:\s*[~～]\s*(\d+))?|(\d+)(?:\s*[~～]\s*(\d+))?))*"
    foreach ($cm in [regex]::Matches($clean, $chainPattern)) {
        $chain = $cm.Value
        $currentPrefix = ''
        $parts = [regex]::Split($chain, '\s*[,，、/]\s*')
        foreach ($part in $parts) {
            $p = $part.Trim()
            if ($p -match '^(?:REQ-)?([A-Z]+)-(\d+)\s*[~～]\s*(?:REQ-([A-Z]+)-)?(\d+)$') {
                $cat = $Matches[1]
                $startStr = $Matches[2]
                $endCat = $Matches[3]
                $endStr = $Matches[4]
                $currentPrefix = "REQ-$cat-"
                if (-not [string]::IsNullOrEmpty($endCat) -and $endCat -ne $cat) {
                    $ids.Add("REQ-$cat-$startStr")
                    $ids.Add("REQ-$endCat-$endStr")
                }
                else {
                    foreach ($x in (Expand-NumberRange -Prefix $currentPrefix -StartStr $startStr -EndStr $endStr)) {
                        $ids.Add($x)
                    }
                }
            }
            elseif ($p -match '^(?:REQ-)?([A-Z]+)-(\d+)$') {
                $currentPrefix = "REQ-$($Matches[1])-"
                $ids.Add("REQ-$($Matches[1])-$($Matches[2])")
            }
            elseif ($currentPrefix -and $p -match '^(\d+)\s*[~～]\s*(\d+)$') {
                foreach ($x in (Expand-NumberRange -Prefix $currentPrefix -StartStr $Matches[1] -EndStr $Matches[2])) {
                    $ids.Add($x)
                }
            }
            elseif ($currentPrefix -and $p -match '^(\d+)$') {
                $ids.Add("$currentPrefix$($Matches[1])")
            }
        }
    }
    return $ids
}

function Extract-UiRefs {
    param([string]$Text)
    $ids = [System.Collections.Generic.List[string]]::new()
    $clean = $Text -replace '`', ''
    $chainPattern = '(?<![A-Za-z0-9-])UI-(\d{2})(?:\s*[~～]\s*(?:UI-)?(\d{2}))?(?:(?:\s*[,，、/]\s*)(?:UI-(\d{2})(?:\s*[~～]\s*(?:UI-)?(\d{2}))?|(\d{2})(?:\s*[~～]\s*(\d{2}))?))*'
    foreach ($cm in [regex]::Matches($clean, $chainPattern)) {
        $chain = $cm.Value
        $parts = [regex]::Split($chain, '\s*[,，、/]\s*')
        foreach ($part in $parts) {
            $p = $part.Trim()
            if ($p -match '^(?:UI-)?(\d{2})\s*[~～]\s*(?:UI-)?(\d{2})$') {
                foreach ($x in (Expand-NumberRange -Prefix 'UI-' -StartStr $Matches[1] -EndStr $Matches[2])) {
                    $ids.Add($x)
                }
            }
            elseif ($p -match '^(?:UI-)?(\d{2})$') {
                $ids.Add("UI-$($Matches[1])")
            }
        }
    }
    return $ids
}

function Extract-TaskRefs {
    param([string]$Text)
    $ids = [System.Collections.Generic.List[string]]::new()
    $clean = $Text -replace '`', ''
    $chainPattern = '(?<![A-Za-z0-9.])T(\d+)\.(\d+)(-[A-Za-z0-9-]+)?(?:\s*[~～]\s*(?:T(\d+)\.(\d+)|([A-Za-z]+)(\d+)))?(?:(?:\s*[,，、/]\s*)(?:T(\d+)\.(\d+)(-[A-Za-z0-9-]+)?(?:\s*[~～]\s*(?:T(\d+)\.(\d+)|([A-Za-z]+)(\d+)))?|([A-Za-z]+)(\d+)(?:\s*[~～]\s*([A-Za-z]+)(\d+))?))*'
    foreach ($cm in [regex]::Matches($clean, $chainPattern)) {
        $chain = $cm.Value
        $currentBase = ''
        $parts = [regex]::Split($chain, '\s*[,，、/]\s*')
        foreach ($part in $parts) {
            $p = $part.Trim()
            if ($p -match '^T(\d+)\.(\d+)\s*[~～]\s*T(\d+)\.(\d+)$') {
                $s1 = [int]$Matches[1]; $n1 = [int]$Matches[2]
                $s2 = [int]$Matches[3]; $n2 = [int]$Matches[4]
                if ($s1 -eq $s2 -and $n2 -ge $n1) {
                    for ($n = $n1; $n -le $n2; $n++) { $ids.Add("T$s1.$n") }
                }
                else {
                    $ids.Add("T$s1.$n1")
                    $ids.Add("T$s2.$n2")
                }
                $currentBase = "T$s2.$n2"
            }
            elseif ($p -match '^(T\d+\.\d+)-([A-Za-z]+)(\d+)\s*[~～]\s*(?:T\d+\.\d+-)?([A-Za-z]+)(\d+)$') {
                $currentBase = $Matches[1]
                $pfx1 = $Matches[2]; $n1 = [int]$Matches[3]
                $pfx2 = $Matches[4]; $n2 = [int]$Matches[5]
                if ($pfx1 -eq $pfx2 -and $n2 -ge $n1) {
                    for ($n = $n1; $n -le $n2; $n++) { $ids.Add("$currentBase-$pfx1$n") }
                }
                else {
                    $ids.Add("$currentBase-$pfx1$n1")
                    $ids.Add("$currentBase-$pfx2$n2")
                }
            }
            elseif ($p -match '^(T\d+\.\d+)(-[A-Za-z0-9-]+)?$') {
                $currentBase = $Matches[1]
                $ids.Add($p)
            }
            elseif ($currentBase -and $p -match '^([A-Za-z]+)(\d+)\s*[~～]\s*([A-Za-z]+)(\d+)$') {
                $pfx1 = $Matches[1]; $n1 = [int]$Matches[2]
                $pfx2 = $Matches[3]; $n2 = [int]$Matches[4]
                if ($pfx1 -eq $pfx2 -and $n2 -ge $n1) {
                    for ($n = $n1; $n -le $n2; $n++) { $ids.Add("$currentBase-$pfx1$n") }
                }
            }
            elseif ($currentBase -and $p -match '^([A-Za-z]+)(\d+)$') {
                $ids.Add("$currentBase-$($Matches[1])$($Matches[2])")
            }
        }
    }
    return $ids
}

# ==============================================================================
# 1. Discover files & check docs/ root loose .md files
# ==============================================================================
$docsDir = Join-Path $RootPath 'docs'
if (-not (Test-Path -LiteralPath $docsDir -PathType Container)) {
    Add-CheckError -FilePath $docsDir -LineNumber 0 -Category 'STRUCTURE' -Message 'Missing docs/ directory.'
}
else {
    Get-ChildItem -LiteralPath $docsDir -Filter '*.md' -File | ForEach-Object {
        Add-CheckError -FilePath $_.FullName -LineNumber 1 -Category 'DOCS-ROOT' -Message "Loose Markdown file in docs/ root is forbidden: $($_.Name)"
    }
}

$scanFiles = [System.Collections.Generic.List[string]]::new()
foreach ($topFile in @('AGENTS.md', 'CONTEXT.md')) {
    $fp = Join-Path $RootPath $topFile
    if (Test-Path -LiteralPath $fp -PathType Leaf) {
        $scanFiles.Add($fp)
    }
}
# Project skills (dev-workflow etc.) are part of the process rules; check their links too.
$skillsDir = Join-Path $RootPath '.agents/skills'
if (Test-Path -LiteralPath $skillsDir -PathType Container) {
    Get-ChildItem -LiteralPath $skillsDir -Filter '*.md' -File -Recurse | Sort-Object FullName | ForEach-Object {
        $scanFiles.Add($_.FullName)
    }
}
if (Test-Path -LiteralPath $docsDir -PathType Container) {
    $refDirPrefix = (Join-Path $docsDir 'reference') + [System.IO.Path]::DirectorySeparatorChar
    Get-ChildItem -LiteralPath $docsDir -Filter '*.md' -File -Recurse | Sort-Object FullName | ForEach-Object {
        if (-not $_.FullName.StartsWith($refDirPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            $scanFiles.Add($_.FullName)
        }
    }
}

# ==============================================================================
# 2. Check Markdown relative links, anchors, and referenced execution evidence
# ==============================================================================
$executionsDir = Join-Path $RootPath 'docs\testing\executions'

foreach ($filePath in $scanFiles) {
    $lines = Read-LinesUtf8 $filePath
    $fileDir = Split-Path -Parent $filePath
    $inFence = $false
    $fenceChar = ''

    for ($i = 0; $i -lt $lines.Count; $i++) {
        $lineNo = $i + 1
        $line = $lines[$i]

        if ($line -match '^\s*(`{3,}|~{3,})') {
            $fc = $Matches[1][0]
            if (-not $inFence) {
                $inFence = $true
                $fenceChar = $fc
            }
            elseif ($fc -eq $fenceChar) {
                $inFence = $false
            }
            continue
        }
        if ($inFence) { continue }

        $lineNoCode = Strip-InlineCode $line
        $reportedExecOnLine = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

        # 2a. Markdown links and images
        foreach ($m in [regex]::Matches($lineNoCode, '!?\[[^\]]*\]\(([^)]+)\)')) {
            $rawTarget = $m.Groups[1].Value.Trim()
            if ($rawTarget.StartsWith('<') -and $rawTarget.EndsWith('>')) {
                $rawTarget = $rawTarget.Substring(1, $rawTarget.Length - 2).Trim()
            }
            # Strip optional link title
            if ($rawTarget -match '^(\S+)\s+["''(]') {
                $rawTarget = $Matches[1]
            }
            if ([string]::IsNullOrWhiteSpace($rawTarget)) { continue }
            if ($rawTarget -match '^(https?|mailto|tel|data|javascript|file|conversation):') {
                continue
            }

            $hashIdx = $rawTarget.IndexOf('#')
            $pathPart = if ($hashIdx -ge 0) { $rawTarget.Substring(0, $hashIdx) } else { $rawTarget }
            $anchorPart = if ($hashIdx -ge 0) { $rawTarget.Substring($hashIdx + 1) } else { '' }

            $targetPath = $null
            if ([string]::IsNullOrEmpty($pathPart)) {
                $targetPath = $filePath
            }
            else {
                $decodedPath = [Uri]::UnescapeDataString($pathPart)
                $targetPath = [System.IO.Path]::GetFullPath((Join-Path $fileDir $decodedPath))
                if (-not (Test-Path -LiteralPath $targetPath)) {
                    $relTarget = Get-RelPath $targetPath
                    # In an isolated docs-only copy without src/, skip historical links to repo src/ or .gitignore
                    if (-not $HasRepoSrc -and ($relTarget -match '^(src/|tests/|scripts/|\.gitignore$|Directory\.Build\.props$|LabelCraft\.sln$)')) {
                        continue
                    }
                    Add-CheckError -FilePath $filePath -LineNumber $lineNo -Category 'BROKEN-LINK' -Message "Target not found: '$rawTarget' (resolved: $relTarget)"
                    if ($decodedPath -match '(exec-\d{4}-\d{2}-\d{2}-[A-Za-z0-9._-]+\.md)$') {
                        [void]$reportedExecOnLine.Add($Matches[1])
                    }
                    continue
                }
            }

            if (-not [string]::IsNullOrEmpty($anchorPart) -and (Test-Path -LiteralPath $targetPath -PathType Leaf) -and $targetPath.EndsWith('.md', [System.StringComparison]::OrdinalIgnoreCase)) {
                $decodedAnchor = [Uri]::UnescapeDataString($anchorPart)
                $anchors = Get-FileAnchors $targetPath
                if (-not $anchors.Contains($decodedAnchor)) {
                    Add-CheckError -FilePath $filePath -LineNumber $lineNo -Category 'BROKEN-ANCHOR' -Message "Anchor '#$anchorPart' not found in $(Get-RelPath $targetPath)"
                }
            }
        }

        # 2b. Referenced execution evidence files (in links or plain text)
        foreach ($m in [regex]::Matches($line, '(?<![A-Za-z0-9_-])(exec-\d{4}-\d{2}-\d{2}-[A-Za-z0-9._-]+\.md)(?![A-Za-z0-9_-])')) {
            $execName = $m.Groups[1].Value
            if ($reportedExecOnLine.Contains($execName)) { continue }
            $execPath = Join-Path $executionsDir $execName
            if (-not (Test-Path -LiteralPath $execPath -PathType Leaf)) {
                Add-CheckError -FilePath $filePath -LineNumber $lineNo -Category 'MISSING-EVIDENCE' -Message "Referenced execution evidence not found: docs/testing/executions/$execName"
                [void]$reportedExecOnLine.Add($execName)
            }
        }
    }
}

# ==============================================================================
# 3. Parse Authoritative Definitions (PRD, task-plan, ui-coverage, test-cases)
# ==============================================================================
$prdPath = Join-Path $RootPath 'docs\design\prd.md'
$taskPlanPath = Join-Path $RootPath 'docs\governance\task-plan.md'
$uiCoveragePath = Join-Path $RootPath 'docs\design\ui-coverage.md'
$testCasesPath = Join-Path $RootPath 'docs\testing\test-cases.md'
$rtmPath = Join-Path $RootPath 'docs\testing\traceability.md'

foreach ($reqDoc in @($prdPath, $taskPlanPath, $uiCoveragePath, $testCasesPath, $rtmPath)) {
    if (-not (Test-Path -LiteralPath $reqDoc -PathType Leaf)) {
        Add-CheckError -FilePath $reqDoc -LineNumber 0 -Category 'MISSING-CORE-DOC' -Message "Required authoritative document missing: $(Get-RelPath $reqDoc)"
    }
}

# 3a. REQ definitions in prd.md
$reqDefs = @{}        # id -> lineNo
$reqCategories = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
if (Test-Path -LiteralPath $prdPath -PathType Leaf) {
    $lines = Read-LinesUtf8 $prdPath
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^\s*-\s+\*\*(REQ-([A-Z]+)-\d+)(?:（[^）]*）|\([^)]*\))?\*\*') {
            $id = $Matches[1]
            [void]$reqCategories.Add($Matches[2])
            if ($reqDefs.ContainsKey($id)) {
                Add-CheckError -FilePath $prdPath -LineNumber ($i + 1) -Category 'DUP-DEF' -Message "Duplicate REQ definition '$id' (first defined at line $($reqDefs[$id]))"
            }
            else {
                $reqDefs[$id] = $i + 1
            }
        }
    }
    if ($reqDefs.Count -eq 0) {
        Add-CheckError -FilePath $prdPath -LineNumber 1 -Category 'MISSING-DEF' -Message 'No REQ definitions found in PRD.'
    }
}

# 3b. Main task (T<m>.<n>) and subtask definitions in task-plan.md
$mainTaskDefs = @{}   # T1.1 -> lineNo
$subTaskDefs = @{}    # T2.4-RC1 -> lineNo
$governanceDefs = @{}
if (Test-Path -LiteralPath $taskPlanPath -PathType Leaf) {
    $lines = Read-LinesUtf8 $taskPlanPath
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        $lineNo = $i + 1
        if ($line -match '^\|\s*\*\*(T\d+\.\d+)\*\*\s*\|') {
            $id = $Matches[1]
            if ($mainTaskDefs.ContainsKey($id)) {
                Add-CheckError -FilePath $taskPlanPath -LineNumber $lineNo -Category 'DUP-DEF' -Message "Duplicate main task definition '$id' (first defined at line $($mainTaskDefs[$id]))"
            }
            else {
                $mainTaskDefs[$id] = $lineNo
            }
        }
        elseif ($line -match '^##\s+(T\d+\.\d+)(?=\s|$|[（(：:])') {
            $id = $Matches[1]
            if ($mainTaskDefs.ContainsKey($id)) {
                Add-CheckError -FilePath $taskPlanPath -LineNumber $lineNo -Category 'DUP-DEF' -Message "Duplicate main task definition '$id' (first defined at line $($mainTaskDefs[$id]))"
            }
            else {
                $mainTaskDefs[$id] = $lineNo
            }
        }
        elseif ($line -match '^\|\s*(?:\*\*)?(T\d+\.\d+-[A-Za-z0-9-]+)(?:\*\*)?(?:\s*/|\s*\|)') {
            $subId = $Matches[1]
            if (-not $subTaskDefs.ContainsKey($subId)) {
                $subTaskDefs[$subId] = $lineNo
            }
        }
        elseif ($line -match '^##\s+(?!T\d+\.)(.+?)（(?:治理，)?\d{4}-\d{2}-\d{2}）$') {
            $governanceDefs[$Matches[1]] = $lineNo
        }
        elseif ($line -match '^#{2,3}\s+(T\d+\.\d+-[A-Za-z0-9-]+)(?=\s|$|[（(：:])') {
            $subId = $Matches[1]
            if (-not $subTaskDefs.ContainsKey($subId)) {
                $subTaskDefs[$subId] = $lineNo
            }
        }
    }
    if ($mainTaskDefs.Count -eq 0) {
        Add-CheckError -FilePath $taskPlanPath -LineNumber 1 -Category 'MISSING-DEF' -Message 'No main task definitions found in task-plan.md.'
    }
}

# 3c. UI definitions in ui-coverage.md
$uiDefs = @{}         # UI-01 -> lineNo
if (Test-Path -LiteralPath $uiCoveragePath -PathType Leaf) {
    $lines = Read-LinesUtf8 $uiCoveragePath
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^\|\s*\*\*(UI-\d{2})\*\*\s*\|') {
            $id = $Matches[1]
            if ($uiDefs.ContainsKey($id)) {
                Add-CheckError -FilePath $uiCoveragePath -LineNumber ($i + 1) -Category 'DUP-DEF' -Message "Duplicate UI definition '$id' (first defined at line $($uiDefs[$id]))"
            }
            else {
                $uiDefs[$id] = $i + 1
            }
        }
    }
    if ($uiDefs.Count -eq 0) {
        Add-CheckError -FilePath $uiCoveragePath -LineNumber 1 -Category 'MISSING-DEF' -Message 'No UI definitions found in ui-coverage.md.'
    }
}

# 3d. TC definitions in test-cases.md
$tcAllDefs = @{}       # id -> lineNo
$tcProductMain = @{}   # id -> lineNo (includes TC-E2E-*, excludes TC-DOC-* and lowercase substeps)
$tcGovernance = @{}    # TC-DOC-* -> lineNo
$tcSubsteps = @{}      # TC-*-NN[a-z] -> lineNo
$deprecatedLines = [System.Collections.Generic.List[hashtable]]::new()

if (Test-Path -LiteralPath $testCasesPath -PathType Leaf) {
    $lines = Read-LinesUtf8 $testCasesPath
    $inDetailSection = $false
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        $lineNo = $i + 1

        if ($line -match '^#{1,6}\s+') {
            $inDetailSection = ($line -match '关键闭环执行细则')
            continue
        }
        if ($inDetailSection) { continue }

        $tcId = $null
        if ($line -match '^\|\s*(?:\*\*)?(TC-[A-Z0-9]+-\d+[a-z]?)(?:\*\*)?(?:\s+[^|]*)?\|') {
            $tcId = $Matches[1]
        }
        elseif ($line -match '^\s*-\s+`(TC-[A-Z0-9]+-\d+[a-z]?)`\s*[：:]') {
            $tcId = $Matches[1]
        }

        if ($tcId) {
            if ($tcAllDefs.ContainsKey($tcId)) {
                Add-CheckError -FilePath $testCasesPath -LineNumber $lineNo -Category 'DUP-DEF' -Message "Duplicate TC definition '$tcId' (first defined at line $($tcAllDefs[$tcId]))"
            }
            else {
                $tcAllDefs[$tcId] = $lineNo
                if ($tcId -match '[a-z]$') {
                    $tcSubsteps[$tcId] = $lineNo
                }
                elseif ($tcId -match '^TC-DOC-\d+$') {
                    $tcGovernance[$tcId] = $lineNo
                }
                else {
                    $tcProductMain[$tcId] = $lineNo
                }
            }

            if ($tcId -notmatch '^TC-DOC-\d+$' -and $line -match '已废弃') {
                $deprecatedLines.Add(@{ Id = $tcId; LineNo = $lineNo; Line = $line })
            }
        }
    }

    # Check substep parent existence
    foreach ($subId in ($tcSubsteps.Keys | Sort-Object)) {
        $parentId = $subId.Substring(0, $subId.Length - 1)
        if (-not $tcProductMain.ContainsKey($parentId) -and -not $tcGovernance.ContainsKey($parentId)) {
            Add-CheckError -FilePath $testCasesPath -LineNumber $tcSubsteps[$subId] -Category 'ORPHAN-SUBSTEP' -Message "Substep '$subId' references non-existent parent case '$parentId'"
        }
    }

    # Check deprecated TC entries specify valid replacement ID(s)
    foreach ($dep in $deprecatedLines) {
        $depId = $dep.Id
        $depLineNo = $dep.LineNo
        $depText = $dep.Line
        $depClause = if ($depText -match '(已废弃[^。|]*)') { $Matches[1] } else { $depText }
        $replacements = @(Extract-TcRefs $depClause | Where-Object { $_ -ne $depId } | Select-Object -Unique)
        if ($replacements.Count -eq 0) {
            Add-CheckError -FilePath $testCasesPath -LineNumber $depLineNo -Category 'DEPRECATED-NO-TARGET' -Message "Deprecated TC '$depId' must specify at least one replacement TC ID."
        }
        else {
            foreach ($repId in $replacements) {
                if (-not $tcAllDefs.ContainsKey($repId)) {
                    Add-CheckError -FilePath $testCasesPath -LineNumber $depLineNo -Category 'DEPRECATED-INVALID-TARGET' -Message "Deprecated TC '$depId' references non-existent replacement '$repId'."
                }
            }
        }
    }
}

# 3e. ADR definitions in docs/design/adr/
$adrDefs = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
$adrDir = Join-Path $RootPath 'docs\design\adr'
if (Test-Path -LiteralPath $adrDir -PathType Container) {
    Get-ChildItem -LiteralPath $adrDir -Filter 'ADR-*.md' -File | ForEach-Object {
        if ($_.Name -match '^(ADR-\d{4})') {
            [void]$adrDefs.Add($Matches[1].ToUpperInvariant())
        }
    }
}

# ==============================================================================
# 4. Validate RTM (traceability.md) Main Mapping & Reverse Traceability
# ==============================================================================
$knownCatsArr = @($reqCategories)
$rtmMainReqs = @{}               # REQ -> lineNo
$rtmReferencedUis = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
$rtmReferencedMainTasks = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
$tcToReqs = @{}                  # TC -> HashSet[REQ]
$govTcInRtm = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)

function Register-TcReqMapping {
    param([string]$TcId, [string]$ReqId)
    if (-not $tcToReqs.ContainsKey($TcId)) {
        $tcToReqs[$TcId] = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    }
    [void]$tcToReqs[$TcId].Add($ReqId)
}

function Test-TaskRefExists {
    param([string]$TaskRef)
    if ($mainTaskDefs.ContainsKey($TaskRef) -or $subTaskDefs.ContainsKey($TaskRef)) {
        return $true
    }
    if ($TaskRef -match '^(T\d+\.\d+)-') {
        return $mainTaskDefs.ContainsKey($Matches[1])
    }
    return $false
}

if (Test-Path -LiteralPath $rtmPath -PathType Leaf) {
    $lines = Read-LinesUtf8 $rtmPath
    $section = 'MAIN'

    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        $lineNo = $i + 1

        if ($line -match '^#{1,6}\s+(.+)$') {
            $h = $Matches[1].Trim()
            if ($h -match '反向索引') { $section = 'REVERSE' }
            elseif ($h -match '复核补充追溯') { $section = 'REVIEW_2026_12_10' }
            elseif ($h -match '七页差距') { $section = 'GAP_2026_12_11' }
            elseif ($h -match '六项变更') { $section = 'RC1_2026_12_14' }
            elseif ($h -match '治理工具追溯') { $section = 'GOVERNANCE' }
            continue
        }

        # Validate all ID references on every line of traceability.md
        $lineReqs = @(Extract-ReqRefs -Text $line -KnownCategories $knownCatsArr | Select-Object -Unique)
        $lineUis = @(Extract-UiRefs -Text $line | Select-Object -Unique)
        $lineTasks = @(Extract-TaskRefs -Text $line | Select-Object -Unique)
        $lineTcs = @(Extract-TcRefs -Text $line | Select-Object -Unique)

        foreach ($r in $lineReqs) {
            if (-not $reqDefs.ContainsKey($r)) {
                Add-CheckError -FilePath $rtmPath -LineNumber $lineNo -Category 'UNKNOWN-REQ' -Message "Unknown REQ '$r' referenced in traceability.md"
            }
        }
        foreach ($u in $lineUis) {
            if (-not $uiDefs.ContainsKey($u)) {
                Add-CheckError -FilePath $rtmPath -LineNumber $lineNo -Category 'UNKNOWN-UI' -Message "Unknown UI '$u' referenced in traceability.md"
            }
            else {
                [void]$rtmReferencedUis.Add($u)
            }
        }
        foreach ($t in $lineTasks) {
            if (-not (Test-TaskRefExists $t)) {
                Add-CheckError -FilePath $rtmPath -LineNumber $lineNo -Category 'UNKNOWN-TASK' -Message "Unknown task '$t' referenced in traceability.md"
            }
            elseif ($t -match '^(T\d+\.\d+)') {
                [void]$rtmReferencedMainTasks.Add($Matches[1])
            }
        }
        foreach ($tc in $lineTcs) {
            if (-not $tcAllDefs.ContainsKey($tc)) {
                Add-CheckError -FilePath $rtmPath -LineNumber $lineNo -Category 'UNKNOWN-TC' -Message "Unknown TC '$tc' referenced in traceability.md"
            }
            elseif ($tcGovernance.ContainsKey($tc)) {
                [void]$govTcInRtm.Add($tc)
            }
        }

        # Section-specific mapping extraction
        if ($section -eq 'MAIN' -and $line -match '^\|\s*\*\*(REQ-[A-Z]+-\d+)\*\*\s*\|') {
            $cols = $line.Trim('|') -split '\|'
            if ($cols.Count -ge 5) {
                $reqId = $Matches[1]
                $tcCol = $cols[4].Trim()

                if ($rtmMainReqs.ContainsKey($reqId)) {
                    Add-CheckError -FilePath $rtmPath -LineNumber $lineNo -Category 'DUP-RTM-REQ' -Message "Duplicate RTM main row for '$reqId' (first at line $($rtmMainReqs[$reqId]))"
                }
                else {
                    $rtmMainReqs[$reqId] = $lineNo
                }

                $rowTcs = @(Extract-TcRefs -Text $tcCol | Select-Object -Unique)
                if ($rowTcs.Count -eq 0) {
                    if ($tcCol -notmatch '(文档范围审查|范围排除|不纳入首期|无首期实现案例|无对应独立功能案例)') {
                        Add-CheckError -FilePath $rtmPath -LineNumber $lineNo -Category 'RTM-MISSING-TC' -Message "RTM row for '$reqId' has no TC mapping and no scope-exclusion justification."
                    }
                }
                else {
                    foreach ($tc in $rowTcs) {
                        if ($tcAllDefs.ContainsKey($tc) -and $reqDefs.ContainsKey($reqId)) {
                            Register-TcReqMapping -TcId $tc -ReqId $reqId
                        }
                    }
                }
            }
        }
        elseif ($section -in @('REVERSE', 'REVIEW_2026_12_10', 'GAP_2026_12_11', 'RC1_2026_12_14')) {
            # Special handling for line like: 反向：TC-UI-13→PRT-05；14→AUTH-01...
            if ($line -match '反向[：:]') {
                $segments = $line -split '[；;。]'
                $lastTcPrefix = ''
                foreach ($seg in $segments) {
                    if ($seg -match '→') {
                        $lr = $seg -split '→', 2
                        $leftText = $lr[0].Trim()
                        $rightText = $lr[1].Trim()
                        $segTcs = @(Extract-TcRefs -Text $leftText)
                        if ($segTcs.Count -gt 0) {
                            if ($segTcs[-1] -match '^(TC-[A-Z0-9]+-)') { $lastTcPrefix = $Matches[1] }
                        }
                        elseif ($lastTcPrefix -and $leftText -match '(\d+[a-z]?)$') {
                            $segTcs = @("$lastTcPrefix$($Matches[1])")
                        }
                        $segReqs = @(Extract-ReqRefs -Text $rightText -KnownCategories $knownCatsArr)
                        foreach ($tc in $segTcs) {
                            if (-not $tcAllDefs.ContainsKey($tc)) {
                                Add-CheckError -FilePath $rtmPath -LineNumber $lineNo -Category 'UNKNOWN-TC' -Message "Unknown TC '$tc' in reverse index"
                                continue
                            }
                            foreach ($r in $segReqs) {
                                if ($reqDefs.ContainsKey($r)) {
                                    Register-TcReqMapping -TcId $tc -ReqId $r
                                }
                            }
                        }
                    }
                    elseif ($seg -match '跨') {
                        $segTcs = @(Extract-TcRefs -Text $seg)
                        $segReqs = @(Extract-ReqRefs -Text $seg -KnownCategories $knownCatsArr)
                        foreach ($tc in $segTcs) {
                            foreach ($r in $segReqs) {
                                if ($tcAllDefs.ContainsKey($tc) -and $reqDefs.ContainsKey($r)) {
                                    Register-TcReqMapping -TcId $tc -ReqId $r
                                }
                            }
                        }
                    }
                }
            }
            elseif ($lineReqs.Count -gt 0 -and $lineTcs.Count -gt 0) {
                foreach ($tc in $lineTcs) {
                    foreach ($r in $lineReqs) {
                        if ($tcAllDefs.ContainsKey($tc) -and $reqDefs.ContainsKey($r)) {
                            Register-TcReqMapping -TcId $tc -ReqId $r
                        }
                    }
                }
            }
        }
    }

    # Check every PRD REQ is present in RTM main table
    foreach ($reqId in ($reqDefs.Keys | Sort-Object)) {
        if (-not $rtmMainReqs.ContainsKey($reqId)) {
            Add-CheckError -FilePath $rtmPath -LineNumber 1 -Category 'MISSING-RTM-REQ' -Message "PRD requirement '$reqId' (prd.md:$($reqDefs[$reqId])) is missing from RTM main table."
        }
    }

    # Check reverse traceability: every product main TC & substep maps to at least one REQ
    foreach ($tcId in ($tcProductMain.Keys | Sort-Object)) {
        if (-not $tcToReqs.ContainsKey($tcId) -or $tcToReqs[$tcId].Count -eq 0) {
            Add-CheckError -FilePath $rtmPath -LineNumber 1 -Category 'UNMAPPED-TC' -Message "Product main case '$tcId' (test-cases.md:$($tcProductMain[$tcId])) has no REQ mapping in traceability.md."
        }
    }
    foreach ($subId in ($tcSubsteps.Keys | Sort-Object)) {
        if (-not $tcToReqs.ContainsKey($subId) -or $tcToReqs[$subId].Count -eq 0) {
            Add-CheckError -FilePath $rtmPath -LineNumber 1 -Category 'UNMAPPED-SUBSTEP' -Message "Substep '$subId' (test-cases.md:$($tcSubsteps[$subId])) has no REQ mapping in traceability.md."
        }
    }

    # Check every UI page and main task is referenced in traceability.md
    foreach ($uiId in ($uiDefs.Keys | Sort-Object)) {
        if (-not $rtmReferencedUis.Contains($uiId)) {
            Add-CheckError -FilePath $rtmPath -LineNumber 1 -Category 'UNMAPPED-UI' -Message "UI page '$uiId' (ui-coverage.md:$($uiDefs[$uiId])) is not referenced in traceability.md."
        }
    }
    foreach ($taskId in ($mainTaskDefs.Keys | Sort-Object)) {
        if (-not $rtmReferencedMainTasks.Contains($taskId)) {
            Add-CheckError -FilePath $rtmPath -LineNumber 1 -Category 'UNMAPPED-TASK' -Message "Main task '$taskId' (task-plan.md:$($mainTaskDefs[$taskId])) is not referenced in traceability.md."
        }
    }

    # Check governance TC-DOC cases are traced separately in traceability.md
    foreach ($govId in ($tcGovernance.Keys | Sort-Object)) {
        if (-not $govTcInRtm.Contains($govId)) {
            Add-CheckError -FilePath $rtmPath -LineNumber 1 -Category 'UNMAPPED-GOV-TC' -Message "Governance case '$govId' (test-cases.md:$($tcGovernance[$govId])) is not traced in traceability.md."
        }
    }
}

# ==============================================================================
# 5. Cross-check ID references in task-plan.md, ui-coverage.md, test-cases.md
# ==============================================================================
foreach ($checkDoc in @($taskPlanPath, $uiCoveragePath, $testCasesPath)) {
    if (-not (Test-Path -LiteralPath $checkDoc -PathType Leaf)) { continue }
    $lines = Read-LinesUtf8 $checkDoc
    $inFence = $false
    $fenceChar = ''
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        $lineNo = $i + 1
        if ($line -match '^\s*(`{3,}|~{3,})') {
            $fc = $Matches[1][0]
            if (-not $inFence) { $inFence = $true; $fenceChar = $fc }
            elseif ($fc -eq $fenceChar) { $inFence = $false }
            continue
        }
        if ($inFence) { continue }

        foreach ($r in (Extract-ReqRefs -Text $line -KnownCategories $knownCatsArr | Select-Object -Unique)) {
            if (-not $reqDefs.ContainsKey($r)) {
                Add-CheckError -FilePath $checkDoc -LineNumber $lineNo -Category 'UNKNOWN-REQ' -Message "Unknown REQ '$r' referenced"
            }
        }
        foreach ($u in (Extract-UiRefs -Text $line | Select-Object -Unique)) {
            if (-not $uiDefs.ContainsKey($u)) {
                Add-CheckError -FilePath $checkDoc -LineNumber $lineNo -Category 'UNKNOWN-UI' -Message "Unknown UI '$u' referenced"
            }
        }
        foreach ($t in (Extract-TaskRefs -Text $line | Select-Object -Unique)) {
            if (-not (Test-TaskRefExists $t)) {
                Add-CheckError -FilePath $checkDoc -LineNumber $lineNo -Category 'UNKNOWN-TASK' -Message "Unknown task '$t' referenced"
            }
        }
        foreach ($tc in (Extract-TcRefs -Text $line | Select-Object -Unique)) {
            if (-not $tcAllDefs.ContainsKey($tc)) {
                Add-CheckError -FilePath $checkDoc -LineNumber $lineNo -Category 'UNKNOWN-TC' -Message "Unknown TC '$tc' referenced"
            }
            elseif ($tc -match '[a-z]$') {
                $parent = $tc.Substring(0, $tc.Length - 1)
                if (-not $tcProductMain.ContainsKey($parent) -and -not $tcGovernance.ContainsKey($parent)) {
                    Add-CheckError -FilePath $checkDoc -LineNumber $lineNo -Category 'ORPHAN-SUBSTEP' -Message "Substep '$tc' has missing parent '$parent'"
                }
            }
        }
        if ($adrDefs.Count -gt 0) {
            foreach ($am in [regex]::Matches($line, '(?<![A-Za-z0-9-])(ADR-\d{4})(?![A-Za-z0-9-])')) {
                $adrId = $am.Groups[1].Value.ToUpperInvariant()
                if (-not $adrDefs.Contains($adrId)) {
                    Add-CheckError -FilePath $checkDoc -LineNumber $lineNo -Category 'UNKNOWN-ADR' -Message "Unknown ADR '$adrId' referenced"
                }
            }
        }
    }
}

# ==============================================================================
# 6. Current task index.
#    Two formats are accepted during the transition to the dev-workflow skill:
#    - V2 (6 columns, see docs/governance/project-profile.md section 8)
#    - V1 (15 columns, legacy). Only the rows present before the V1 migration can omit new fields.
$script:TaskStates = '待开始','进行中','已实现','待验证','待复核','需整改','待现场验收','已阻塞','已完成','已取消'
$script:IndexLegacy = 'T2.9','T2.8-RC1','T3.5','T2.4-RC6','T2.4-RC7','T2.4-RC8','T2.1-RC2','T2.7-RC4','T2.8','T2.7-RC3','T2.7-RC2','T2.7-RC1','T3 Code 协作优化第一阶段'
$script:IndexV2Columns = '任务|状态|下一步|执行记录|级别|复核'

function Get-IndexFields([string]$Line) {
    return @(($Line.Trim() -replace '^\||\|$','') -split '\|' | ForEach-Object { $_.Trim().Trim([char]96) })
}

function Test-TaskIndex {
    $path = Join-Path $RootPath 'docs/governance/status-now.md'
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
        Add-CheckError $path 0 'INDEX-FORMAT' 'Missing task index'
        return
    }
    foreach ($line in (Read-LinesUtf8 $path)) {
        if ($line -match '^\s*\|' -and ((Get-IndexFields $line) -join '|') -ceq $script:IndexV2Columns) {
            Test-TaskIndexV2 $path
            return
        }
    }
    Test-TaskIndexV1 $path
}

function Test-TaskIndexV2([string]$path) {
    $seen = @{}
    $unknown = @()
    $header = $false
    $n = 0
    $link = '\[[^\]]+\]\((?![a-z]+:)[^)]+\.md(?:#[^)]+)?\)'
    $execLink = '\]\(\.\./testing/executions/exec-\d{4}-\d{2}-\d{2}-[^/)]+\.md(?:#[^)]+)?\)'
    $verdicts = '通过','降级通过','待复核','需整改','豁免','不适用'
    foreach ($line in (Read-LinesUtf8 $path)) {
        $n++
        if ($line -notmatch '^\s*\|') { continue }
        $fields = Get-IndexFields $line
        if (($fields -join '|') -ceq $script:IndexV2Columns) { $header = $true; continue }
        if ($line -match '^[\s|:-]+$') { continue }
        $id = $fields[0]
        if ($fields.Count -ne 6) {
            Add-CheckError $path $n 'INDEX-FORMAT' "Expected 6 fields: $id"
            continue
        }
        $id,$state,$next,$entry,$level,$verdict = $fields
        $old = $id -in $script:IndexLegacy
        if ($seen.ContainsKey($id)) { Add-CheckError $path $n 'TASK-01' "Duplicate $id (line $($seen[$id]))" }
        $seen[$id] = $n
        if (!$mainTaskDefs.ContainsKey($id) -and !$subTaskDefs.ContainsKey($id) -and !$governanceDefs.ContainsKey($id)) {
            Add-CheckError $path $n 'TASK-02' "No exact plan definition: $id"
        }
        if ($state -eq '进行中' -and $next -match '^(|无|-|待核对)$') { Add-CheckError $path $n 'TASK-03' "$id missing next action" }
        if ($entry -notmatch $link) { Add-CheckError $path $n 'TASK-04' "$id missing record link" }
        foreach ($m in [regex]::Matches($entry, '\]\(([^)#]+\.md)(?:#[^)]+)?\)')) {
            if (!(Test-Path -LiteralPath (Join-Path (Split-Path $path) $m.Groups[1].Value) -PathType Leaf)) {
                Add-CheckError $path $n 'TASK-04' "$id missing record file: $($m.Groups[1].Value)"
            }
        }
        if ($state -notin $script:TaskStates) { Add-CheckError $path $n 'TASK-05' "$id invalid state: $state" }
        $legacyGap = $old -and ($level -in '','待核对' -or $verdict -in '','待核对')
        if ($legacyGap) { $unknown += $id }
        if ($level -cnotin 'L1','L2','L3' -and !($old -and $level -in '','待核对')) {
            Add-CheckError $path $n 'PLAN-02' "$id invalid complexity: $level"
        }
        if ($verdict -notin $verdicts -and !($old -and $verdict -in '','待核对')) {
            Add-CheckError $path $n 'REVIEW-01' "$id invalid review verdict: $verdict"
        }
        if ($verdict -eq '不适用' -and $level -ne 'L1') {
            Add-CheckError $path $n 'REVIEW-02' "$id review '不适用' is only allowed for L1"
        }
        if ($state -in '已完成','待现场验收') {
            if ($entry -notmatch $execLink) { Add-CheckError $path $n 'DONE-01' "$id missing execution evidence" }
            if ($verdict -notin '通过','降级通过','豁免','不适用') { Add-CheckError $path $n 'DONE-02' "$id incomplete independent review: $verdict" }
        }
    }
    if (!$header -or !$seen.Count) { Add-CheckError $path 1 'INDEX-FORMAT' 'Missing task index header or rows' }
    if ($unknown.Count) { Write-Warning "[INDEX-LEGACY] 待核对存量任务：$($unknown -join ', ')" }
}

function Test-TaskIndexV1([string]$path) {
    $legacy = 'T2.9','T2.8-RC1','T3.5','T2.4-RC6','T2.4-RC7','T2.4-RC8','T2.1-RC2','T2.7-RC4','T2.8','T2.7-RC3','T2.7-RC2','T2.7-RC1','T3 Code 协作优化第一阶段'
    $columns = '任务|状态|下一动作|主线程|交接入口|复杂度|阶段|方案依据|执行模型|例外依据|开发委派|复核委派|复核|案例|文档'
    $models = @{ '协调'='主线'; '拆解'='Terra'; '开发'='Neon'; '整改'='Neon'; '复核'='Terra'; '复验'='Terra' }
    $seen = @{}
    $owners = @{}
    $unknown = @()
    $header = $false
    $n = 0
    $link = '\[[^\]]+\]\((?![a-z]+:)[^)]+\.md(?:#[^)]+)?\)'
    foreach ($line in (Read-LinesUtf8 $path)) {
        $n++
        if ($line -notmatch '^\s*\|') { continue }
        $fields = @(($line.Trim() -replace '^\||\|$','') -split '\|' | ForEach-Object { $_.Trim().Trim([char]96) })
        if (($fields -join '|') -ceq $columns) { $header = $true; continue }
        if ($line -match '^[\s|:-]+$') { continue }
        $id = $fields[0]
        $old = $id -in $legacy
        if ($old -and $fields.Count -eq 5) { $fields += @('待核对') * 10 }
        if ($fields.Count -ne 15) {
            Add-CheckError $path $n 'INDEX-FORMAT' "Expected 15 fields: $id"
            continue
        }
        $id,$state,$next,$thread,$entry,$level,$phase,$approval,$model,$exception,$dev,$review,$verdict,$cases,$docs = $fields
        if ($seen.ContainsKey($id)) { Add-CheckError $path $n 'TASK-01' "Duplicate $id (line $($seen[$id]))" }
        $seen[$id] = $n
        if (!$mainTaskDefs.ContainsKey($id) -and !$subTaskDefs.ContainsKey($id) -and !$governanceDefs.ContainsKey($id)) {
            Add-CheckError $path $n 'TASK-02' "No exact plan definition: $id"
        }
        if ($state -eq '进行中' -and $next -match '^(|无|-|待核对)$') { Add-CheckError $path $n 'TASK-03' "$id missing next action" }
        if ($entry -notmatch $link) { Add-CheckError $path $n 'TASK-04' "$id missing handoff link" }
        foreach ($m in [regex]::Matches($entry, '\]\(([^)#]+\.md)(?:#[^)]+)?\)')) {
            if (!(Test-Path -LiteralPath (Join-Path (Split-Path $path) $m.Groups[1].Value) -PathType Leaf)) {
                Add-CheckError $path $n 'TASK-04' "$id missing handoff file: $($m.Groups[1].Value)"
            }
        }
        if ($state -notin $script:TaskStates) {
            Add-CheckError $path $n 'TASK-05' "$id invalid state: $state"
        }
        if ($thread -match '^t3-thread://v2/[^/\s]+/[^/\s]+$') {
            if ($state -notin '已完成','已取消') {
                if ($owners.ContainsKey($thread)) { Write-Warning "[TASK-06] status-now.md:$n $id shares thread with $($owners[$thread])" }
                $owners[$thread] = $id
            }
        } elseif (!$old -or $thread -notin '','待核对') { Add-CheckError $path $n 'INDEX-FORMAT' "$id invalid main thread" }

        $missing = @($fields[5..14] | Where-Object { $_ -in '','待核对' })
        if ($old -and ($missing.Count -or $thread -in '','待核对')) { $unknown += $id }
        if (!$old -and $missing.Count) { Add-CheckError $path $n 'INDEX-FORMAT' "$id incomplete new fields" }
        if ($level -cnotin 'L1','L2','L3' -and !($old -and $level -in '','待核对')) {
            Add-CheckError $path $n 'PLAN-02' "$id invalid complexity: $level"
        }
        if ($level -eq 'L3' -and ($approval -notmatch $link -or $approval -match '待确认|未确认|已拒绝') -and !($old -and $approval -in '','待核对')) {
            Add-CheckError $path $n 'PLAN-01' "$id missing confirmed plan"
        }
        $authorized = $exception -match $link -and $exception -match '用户授权'
        if ($model -eq 'Carbon' -and ($exception -notmatch $link -or $exception -notmatch '额度不足')) {
            if (!$old -or $exception -notin '','待核对') { Add-CheckError $path $n 'MODEL-02' "$id missing Terra quota evidence" }
        }
        if ($model -notin '','待核对','Terra','Neon','Carbon','主线' -and !$authorized) {
            Add-CheckError $path $n 'MODEL-01' "$id unknown model: $model"
        }
        elseif (!$old -or $phase -notin '','待核对') {
            $fallback = $model -eq 'Carbon' -and $models[$phase] -eq 'Terra'
            if (!$models.ContainsKey($phase) -or ($model -ne $models[$phase] -and !$fallback -and !$authorized -and !($old -and $model -in '','待核对'))) {
                Add-CheckError $path $n 'MODEL-01' "$id invalid phase/model: $phase/$model"
            }
        }
        if ($dev -notin '','无','待核对' -and $dev -eq $review) { Add-CheckError $path $n 'MODEL-03' "$id reused implementation delegation" }
        if ($verdict -eq '豁免' -and !$authorized -and !($old -and $exception -in '','待核对')) {
            Add-CheckError $path $n 'DONE-02' "$id missing review exemption evidence"
        }
        if ($state -eq '已完成') {
            if ($entry -notmatch '\]\(\.\./testing/executions/exec-\d{4}-\d{2}-\d{2}-[^/)]+\.md(?:#[^)]+)?\)') {
                Add-CheckError $path $n 'DONE-01' "$id missing execution evidence"
            }
            if (!($old -and $verdict -in '','待核对') -and $verdict -ne '豁免' -and
                ($verdict -ne '通过' -or $review -eq '无' -or $dev -eq '无')) {
                Add-CheckError $path $n 'DONE-02' "$id incomplete independent review"
            }
            if ($cases -ne '通过' -and !($old -and $cases -in '','待核对')) { Add-CheckError $path $n 'DONE-03' "$id tests: $cases" }
            if ($docs -notin '已同步','无影响' -and !($old -and $docs -in '','待核对')) { Add-CheckError $path $n 'DONE-04' "$id documents: $docs" }
        }
    }
    if (!$header -or !$seen.Count) { Add-CheckError $path 1 'INDEX-FORMAT' 'Missing task index header or rows' }
    if ($unknown.Count) { Write-Warning "[INDEX-LEGACY] 待核对存量任务：$($unknown -join ', ')" }
}
Test-TaskIndex

# ==============================================================================
# 7. Summary & Exit
# ==============================================================================
Write-Output "LabelCraft Documentation Check"
Write-Output "Root: $RootPath"
Write-Output ("Scanned Markdown files: {0}" -f $scanFiles.Count)
Write-Output ("Counts: REQ={0}, MainTasks={1}, UI={2}, ProductMainTC={3}, GovernanceTC={4}, Substeps={5}" -f `
    $reqDefs.Count, $mainTaskDefs.Count, $uiDefs.Count, $tcProductMain.Count, $tcGovernance.Count, $tcSubsteps.Count)

if ($errors.Count -gt 0) {
    Write-Output ("Status: FAILED ({0} issue(s))" -f $errors.Count)
    foreach ($err in $errors) {
        Write-Output "  $err"
    }
    exit 1
}

Write-Output "Status: PASSED (0 issues)"
exit 0

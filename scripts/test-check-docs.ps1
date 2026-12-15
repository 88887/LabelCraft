#requires -Version 7.0
# Mutation tests use only disposable copies of the repository's documentation.
$ErrorActionPreference = 'Stop'
$checker = Join-Path $PSScriptRoot 'check-docs.ps1'
$source = Split-Path $PSScriptRoot
$fixture = Join-Path ([IO.Path]::GetTempPath()) ("AutoLabel-docs-" + [guid]::NewGuid().ToString('N'))
$folder = New-Item -ItemType Directory -Path $fixture
function Test-DocMutation($file, $before, $after, $expected, $exitCode = 1) {
    $path = Join-Path $fixture $file
    $original = [IO.File]::ReadAllText($path)
    if (!$original.Contains($before)) { throw "Fixture text missing: $before" }
    $inputText = $original.Replace($before, $after)
    try {
        [IO.File]::WriteAllText($path, $inputText)
        $result = (& pwsh -NoProfile -File $checker -Root $fixture 2>&1 | Out-String)
        if ($LASTEXITCODE -ne $exitCode -or $result -notmatch $expected) {
            throw "Unexpected result for $before -> $after ($LASTEXITCODE): $result"
        }
        if ([IO.File]::ReadAllText($path) -cne $inputText) { throw "Modified input: $file" }
        Write-Output "PASS $file | $before -> $after"
    } finally {
        [IO.File]::WriteAllText($path, $original)
    }
}

try {
    foreach ($name in 'AGENTS.md','CONTEXT.md') {
        Copy-Item -LiteralPath (Join-Path $source $name) -Destination $fixture
    }
    Get-ChildItem -LiteralPath (Join-Path $source 'docs') -Recurse -File -Include *.md,*.png | ForEach-Object {
        $target = Join-Path $fixture ([IO.Path]::GetRelativePath($source, $_.FullName))
        [void][IO.Directory]::CreateDirectory((Split-Path $target))
        Copy-Item -LiteralPath $_.FullName -Destination $target
    }
    $cases = 'docs/testing/test-cases.md'
    $rtm = 'docs/testing/traceability.md'
    Test-DocMutation $rtm 'TC-FILE-01~09' 'TC-FILE-01`~`09' 'Status: PASSED' 0
    Test-DocMutation $cases '| TC-DS-02 |' '| removed |' 'UNKNOWN-TC.*TC-DS-02'
    Test-DocMutation $rtm 'TC-DS-02' 'unmapped' 'UNMAPPED-TC.*TC-DS-02'
    Test-DocMutation $cases '| TC-E2E-01 |' '| TC-E2E-02 |' 'TC-E2E-0[12]'
    Test-DocMutation $cases '| TC-UI-17a ' '| TC-UI-99a ' 'TC-UI-99'
    Test-DocMutation $rtm 'TC-FILE-01~09' 'TC-FILE-01~99' 'TC-FILE-'
    Test-DocMutation 'AGENTS.md' 'workflow.md#doc-sync' 'missing.md' 'missing.md'
    Test-DocMutation 'AGENTS.md' '#doc-sync' '#missing-anchor' 'missing-anchor'
    Test-DocMutation 'AGENTS.md' 'docs/governance/workflow.md#doc-sync' 'docs/testing/executions/exec-2099-01-01-missing.md' 'missing.md'
    Test-DocMutation $rtm '| **REQ-DES-04** |' '| **REQ-DES-03** |' 'REQ-DES-0[34]'
    Test-DocMutation $rtm 'TC-DOC-04' 'unmapped' 'TC-DOC-04'
    Test-DocMutation $rtm 'TC-UI-19a' 'TC-UI-99a' 'TC-UI-99'
    Test-DocMutation $cases '已废弃，改用 TC-UI-19a' '已废弃' 'TC-UI-19|废弃'
} finally {
    if ($folder.FullName -eq [IO.Path]::GetFullPath($fixture) -and
        $folder.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        $folder.Name -match '^AutoLabel-docs-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $folder.FullName -Recurse -Force
    }
}

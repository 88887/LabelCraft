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

    # Two synthetic subtasks share a parent but must resolve independently.
    $index = 'docs/governance/status-now.md'
    Add-Content (Join-Path $fixture 'docs/governance/task-plan.md') "`n### T2.7-ProbeA test`n### T2.7-ProbeB test"
    $active = '| T2.7-ProbeA | 进行中 | 开发校验 | `t3-thread://v2/test/a` | [流水](task-status.md) | L3 | 开发 | [确认](task-plan.md#phase-two) | Neon | 无 | dev-a | 无 | 待复核 | 待验证 | 待补充 |'
    $done = '| T2.7-ProbeB | 已完成 | 无 | `t3-thread://v2/test/b` | [证据](../testing/executions/exec-2026-12-15-t3-coordination.md) | L2 | 复核 | 无 | Terra | 无 | dev-b | rev-b | 通过 | 通过 | 已同步 |'
    $indexPath = Join-Path $fixture $index
    $indexText = [IO.File]::ReadAllText($indexPath)
    $divider = [regex]::Match($indexText, '(?m)^\|[ |:-]+\|\r?$')
    if (!$divider.Success) { throw 'Missing task index table' }
    $indexText = $indexText.Insert($divider.Index + $divider.Length, "`n$active`n$done")
    [IO.File]::WriteAllText($indexPath, $indexText)
    Test-DocMutation $index '开发校验' '继续验证' 'Status: PASSED' 0
    Test-DocMutation $index $active "$active`n$active" 'TASK-01'
    Test-DocMutation $index 'T2.7-ProbeA' 'T2.7-Undefined' 'TASK-02'
    Test-DocMutation $index '开发校验' ' ' 'TASK-03'
    Test-DocMutation $index '[证据](../testing/executions/exec-2026-12-15-t3-coordination.md)' '[证据](../testing/executions/exec-2099-01-01-gone.md)' 'TASK-04'
    Test-DocMutation $index '进行中 | 开发校验' '未知 | 开发校验' 'TASK-05'
    Test-DocMutation $index $done ($done.Replace('已完成','待验证').Replace('test/b','test/a')) 'TASK-06' 0
    Test-DocMutation $index '| Neon | 无 | dev-a' '| Terra | 无 | dev-a' 'MODEL-01'
    Test-DocMutation $index '| Terra | 无 | dev-b' '| Carbon | 无 | dev-b' 'MODEL-02'
    Test-DocMutation $index '| Terra | 无 | dev-b' '| Carbon | 额度不足 [记录](task-status.md) | dev-b' 'Status: PASSED' 0
    Test-DocMutation $index 'rev-b' 'dev-b' 'MODEL-03'
    Test-DocMutation $index '[确认](task-plan.md#phase-two)' '待确认' 'PLAN-01'
    Test-DocMutation $index 'L3 | 开发 | [确认]' 'L4 | 开发 | [确认]' 'PLAN-02'
    Test-DocMutation $index '[证据](../testing/executions/exec-2026-12-15-t3-coordination.md)' '[计划](task-plan.md)' 'DONE-01'
    Test-DocMutation $index 'rev-b | 通过' 'rev-b | 待复核' 'DONE-02'
    Test-DocMutation $index 'rev-b | 通过 | 通过' 'rev-b | 通过 | 失败' 'DONE-03'
    Test-DocMutation $index 'rev-b | 通过 | 通过 | 已同步' 'rev-b | 通过 | 通过 | 未同步' 'DONE-04'
    $short = (($active -split ' \| ')[0..4] -join ' | ') + ' |'
    Test-DocMutation $index $active $short 'INDEX-FORMAT'
    Test-DocMutation $index 'L3 | 开发 | [确认]' '待核对 | 开发 | [确认]' 'PLAN-02'
    Test-DocMutation $index '[确认](task-plan.md#phase-two)' '[待确认](task-plan.md#phase-two)' 'PLAN-01'
    Test-DocMutation $index 'rev-b | 通过' 'rev-b | 豁免' 'DONE-02'
    $legacy = [regex]::Match($indexText, '(?m)^\| T2\.9 \|[^\r\n]+').Value
    if (!$legacy) { $legacy = $active }
    Test-DocMutation $index $legacy ($short.Replace('T2.7-ProbeA','T2.9')) 'INDEX-LEGACY.*T2\.9' 0
} finally {
    if ($folder.FullName -eq [IO.Path]::GetFullPath($fixture) -and
        $folder.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        $folder.Name -match '^AutoLabel-docs-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $folder.FullName -Recurse -Force
    }
}

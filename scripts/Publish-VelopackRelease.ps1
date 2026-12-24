<#
.SYNOPSIS
    构建并打包 LabelCraft 桌面端 Velopack 安装/增量更新包（支持离线内网）及可选 SDK 交付包。
.DESCRIPTION
    从 Directory.Build.props 读取唯一真相版本号（VersionPrefix，四段 Major.Schema.Patch1.Patch2），
    发布 LabelCraft.Desktop、LabelCraft.Mcp 与 LabelCraft.ShellExt.dll，调用 Velopack (vpk) 生成
    Setup 安装包、.nupkg 全量/增量更新包与 releases.win.json，并输出 SHA256SUMS.txt。
    产出的 Releases 目录可直接上传至 GitHub Releases、内网 HTTP 静态目录或局域网共享目录（UNC）。
#>
[CmdletBinding()]
param(
    [string]$OutputDir = "artifacts\releases",
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [bool]$SelfContained = $true,
    [switch]$Offline,
    [switch]$IncludeSdk,
    [string]$ReleaseNotesPath = "",
    [string]$Channel = "win"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$propsPath = Join-Path $repoRoot "Directory.Build.props"
if (-not (Test-Path $propsPath)) {
    throw "未找到 Directory.Build.props：$propsPath"
}

[xml]$propsXml = Get-Content -Path $propsPath -Raw -Encoding UTF8
$versionPrefix = ($propsXml.Project.PropertyGroup.VersionPrefix | Select-Object -First 1).Trim()
if ([string]::IsNullOrWhiteSpace($versionPrefix)) {
    throw "无法从 Directory.Build.props 读取 VersionPrefix。"
}

$effectiveFourPartVersion = $versionPrefix

if ($effectiveFourPartVersion -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') {
    throw "版本号格式无效：$effectiveFourPartVersion（须为 Major.Schema.Patch1.Patch2 或三段版本号）。"
}

function ConvertTo-VelopackSemVer([string]$rawVersion) {
    $parts = $rawVersion.Split('.')
    if ($parts.Length -eq 3) {
        return $rawVersion
    }
    if ($parts.Length -eq 4) {
        if ([int]$parts[3] -eq 0) {
            return "$($parts[0]).$($parts[1]).$($parts[2])"
        }
        # Velopack 要求严格单调递增的 SemVer 3 段主版本；末位非 0 时保留前 3 段并报错提示改用 Patch1 递增或显式 SemVer。
        throw "四段版本号 '$rawVersion' 末位非 0，Velopack SemVer 不支持 4 段主版本。请将 Patch1 递增（例如 $($parts[0]).$($parts[1]).$([int]$parts[2] + 1).0）以保证严格单调升级顺序。"
    }
    throw "不支持的版本号格式：$rawVersion"
}

$velopackVersion = ConvertTo-VelopackSemVer $effectiveFourPartVersion
Write-Host "[LabelCraft Release] Directory.Build.props VersionPrefix = $versionPrefix"
Write-Host "[LabelCraft Release] Effective Version = $effectiveFourPartVersion -> Velopack SemVer = $velopackVersion"

$vpkCmd = Get-Command vpk -ErrorAction SilentlyContinue
if (-not $vpkCmd) {
    throw "未找到 vpk 命令。请先执行: dotnet tool install -g vpk --version 1.2.161"
}

$resolvedOutputDir = if ([System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir
} else {
    Join-Path $repoRoot $OutputDir
}
$stageDir = Join-Path $repoRoot "artifacts\velopack-stage-$velopackVersion"
if (Test-Path $stageDir) {
    Remove-Item -Path $stageDir -Recurse -Force
}
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
New-Item -ItemType Directory -Path $resolvedOutputDir -Force | Out-Null

$restoreArgs = @()
if ($Offline) {
    $restoreArgs += "--no-restore"
    Write-Host "[LabelCraft Release] 离线模式已启用（--no-restore），依赖须预先缓存于本机 NuGet 缓存。"
}

$desktopProj = Join-Path $repoRoot "src\LabelCraft.Desktop\LabelCraft.Desktop.csproj"
$mcpProj = Join-Path $repoRoot "src\LabelCraft.Mcp\LabelCraft.Mcp.csproj"
$selfContainedArg = if ($SelfContained) { "true" } else { "false" }

Write-Host "[LabelCraft Release] 发布 LabelCraft.Desktop ($Runtime, SelfContained=$selfContainedArg)..."
$publishArgs = @(
    "publish", $desktopProj,
    "-c", $Configuration,
    "-r", $Runtime,
    "--self-contained", $selfContainedArg,
    "-o", $stageDir,
    "-p:VersionPrefix=$effectiveFourPartVersion",
    "-p:DebugType=None",
    "-p:DebugSymbols=false"
) + $restoreArgs
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "LabelCraft.Desktop 发布失败（退出码 $LASTEXITCODE）。"
}

Write-Host "[LabelCraft Release] 发布 LabelCraft.Mcp ($Runtime)..."
$mcpStageDir = Join-Path $repoRoot "artifacts\velopack-mcp-stage-$velopackVersion"
if (Test-Path $mcpStageDir) { Remove-Item -Path $mcpStageDir -Recurse -Force }
$mcpPublishArgs = @(
    "publish", $mcpProj,
    "-c", $Configuration,
    "-r", $Runtime,
    "--self-contained", $selfContainedArg,
    "-o", $mcpStageDir,
    "-p:VersionPrefix=$effectiveFourPartVersion",
    "-p:DebugType=None",
    "-p:DebugSymbols=false"
) + $restoreArgs
& dotnet @mcpPublishArgs
if ($LASTEXITCODE -ne 0) {
    throw "LabelCraft.Mcp 发布失败（退出码 $LASTEXITCODE）。"
}
foreach ($mcpFile in @("LabelCraft.Mcp.exe", "LabelCraft.Mcp.dll", "LabelCraft.Mcp.deps.json", "LabelCraft.Mcp.runtimeconfig.json")) {
    $srcPath = Join-Path $mcpStageDir $mcpFile
    if (Test-Path $srcPath) {
        Copy-Item -Path $srcPath -Destination (Join-Path $stageDir $mcpFile) -Force
    }
}
Remove-Item -Path $mcpStageDir -Recurse -Force

# 强制附带原生 C++ COM 缩略图扩展（fail-closed：缺失则阻断发布，避免静默产出无法注册缩略图的安装包）
$shellExtCandidates = @(
    (Join-Path $repoRoot "src\LabelCraft.ShellExt\build\Release\LabelCraft.ShellExt.dll"),
    (Join-Path $repoRoot "src\LabelCraft.ShellExt\build\LabelCraft.ShellExt.dll")
)
$shellExtSource = $null
foreach ($candidate in $shellExtCandidates) {
    if (Test-Path $candidate) {
        $shellExtSource = $candidate
        break
    }
}
if ([string]::IsNullOrWhiteSpace($shellExtSource)) {
    throw "未找到原生缩略图扩展 LabelCraft.ShellExt.dll（请先构建 src\LabelCraft.ShellExt）。为避免安装包缺失缩略图关联，已中止打包。"
}
$shellExtDest = Join-Path $stageDir "LabelCraft.ShellExt.dll"
Copy-Item -Path $shellExtSource -Destination $shellExtDest -Force
if (-not (Test-Path $shellExtDest)) {
    throw "复制 LabelCraft.ShellExt.dll 到发布暂存目录失败：$shellExtDest"
}
Write-Host "[LabelCraft Release] 已核验并纳入 LabelCraft.ShellExt.dll ($shellExtSource)"

$iconPath = Join-Path $repoRoot "src\LabelCraft.Desktop\Assets\Brand\LabelCraft.ico"
$vpkArgs = @(
    "pack",
    "--packId", "LabelCraftApp",
    "--packTitle", "LabelCraft",
    "--packAuthors", "LabelCraft",
    "--packVersion", $velopackVersion,
    "--packDir", $stageDir,
    "--mainExe", "LabelCraft.Desktop.exe",
    "--outputDir", $resolvedOutputDir,
    "--runtime", $Runtime,
    "--channel", $Channel
)
if (Test-Path $iconPath) {
    $vpkArgs += @("--icon", $iconPath)
}
if (-not [string]::IsNullOrWhiteSpace($ReleaseNotesPath) -and (Test-Path $ReleaseNotesPath)) {
    $vpkArgs += @("--releaseNotes", (Resolve-Path $ReleaseNotesPath).Path)
}

Write-Host "[LabelCraft Release] 调用 vpk pack 生成 Velopack 安装包与更新清单..."
& vpk @vpkArgs
if ($LASTEXITCODE -ne 0) {
    throw "vpk pack 失败（退出码 $LASTEXITCODE）。"
}

if ($IncludeSdk) {
    Write-Host "[LabelCraft Release] 打包 LabelCraft.Sdk (net472 x86/x64 + net10.0)..."
    $sdkProj = Join-Path $repoRoot "src\LabelCraft.Sdk\LabelCraft.Sdk.csproj"
    $sdkStageDir = Join-Path $repoRoot "artifacts\velopack-sdk-stage-$velopackVersion"
    if (Test-Path $sdkStageDir) { Remove-Item -Path $sdkStageDir -Recurse -Force }
    New-Item -ItemType Directory -Path $sdkStageDir -Force | Out-Null

    foreach ($tfm in @("net472", "net10.0-windows")) {
        $tfmOut = Join-Path $sdkStageDir $tfm
        $sdkArgs = @(
            "build", $sdkProj,
            "-c", $Configuration,
            "-f", $tfm,
            "-o", $tfmOut,
            "-p:VersionPrefix=$effectiveFourPartVersion"
        ) + $restoreArgs
        & dotnet @sdkArgs
        if ($LASTEXITCODE -ne 0) {
            throw "LabelCraft.Sdk ($tfm) 构建失败（退出码 $LASTEXITCODE）。"
        }
    }

    foreach ($notice in @("LICENSE", "THIRD-PARTY-NOTICES.txt")) {
        $noticePath = Join-Path $repoRoot $notice
        if (Test-Path $noticePath) {
            Copy-Item -Path $noticePath -Destination (Join-Path $sdkStageDir $notice) -Force
        }
    }

    $sdkZipPath = Join-Path $resolvedOutputDir "LabelCraft.Sdk-$effectiveFourPartVersion.zip"
    if (Test-Path $sdkZipPath) { Remove-Item -Path $sdkZipPath -Force }
    Compress-Archive -Path (Join-Path $sdkStageDir "*") -DestinationPath $sdkZipPath -Force
    Remove-Item -Path $sdkStageDir -Recurse -Force
    Write-Host "[LabelCraft Release] 已生成 SDK 交付包：$sdkZipPath"
}

# 生成 SHA256SUMS.txt
$shaPath = Join-Path $resolvedOutputDir "SHA256SUMS.txt"
$hashLines = Get-ChildItem -Path $resolvedOutputDir -File |
    Where-Object { $_.Name -ne "SHA256SUMS.txt" } |
    Sort-Object Name |
    ForEach-Object {
        $hash = (Get-FileHash -Path $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $($_.Name)"
    }
[System.IO.File]::WriteAllLines($shaPath, $hashLines, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "[LabelCraft Release] 打包完成！输出目录：$resolvedOutputDir"
foreach ($requiredFile in @("releases.win.json", "LabelCraftApp-win-Setup.exe", "LabelCraftApp-$velopackVersion-full.nupkg", "SHA256SUMS.txt")) {
    $requiredPath = Join-Path $resolvedOutputDir $requiredFile
    if (-not (Test-Path $requiredPath)) {
        throw "打包后产物核验失败，缺少必需文件：$requiredFile"
    }
}
Get-ChildItem -Path $resolvedOutputDir -File | Select-Object Name, Length | Format-Table -AutoSize

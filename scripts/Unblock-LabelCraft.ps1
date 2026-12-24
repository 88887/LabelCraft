<#
.SYNOPSIS
    解除指定目录下所有文件的网络来源锁定（Zone.Identifier / MOTW）
.PARAMETER TargetDir
    要解除锁定的目录路径，默认为脚本所在目录
#>
param(
    [string]$TargetDir = $PSScriptRoot
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -Path $TargetDir -PathType Container)) {
    throw "目录不存在：$TargetDir"
}

Get-ChildItem -Path $TargetDir -Recurse -File | Unblock-File
Write-Host "[完成] 已解除目录文件锁定：$TargetDir" -ForegroundColor Green

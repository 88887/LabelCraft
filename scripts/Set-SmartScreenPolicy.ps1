#Requires -RunAsAdministrator
<#
.SYNOPSIS
    配置本地策略：Windows Defender SmartScreen（资源管理器）
.PARAMETER Mode
    Warn    : 已启用 - 仅警告（默认，允许点击“仍要运行”）
    Off     : 已禁用（仅限完全离线产线工控机）
    Restore : 恢复未配置（系统默认）
#>
param(
    [ValidateSet('Warn', 'Off', 'Restore')]
    [string]$Mode = 'Warn'
)

$ErrorActionPreference = 'Stop'
$PolicyPath = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System'

if (-not (Test-Path $PolicyPath)) {
    New-Item -Path $PolicyPath -Force | Out-Null
}

switch ($Mode) {
    'Warn' {
        Set-ItemProperty -Path $PolicyPath -Name 'EnableSmartScreen' -Type DWord -Value 1
        Set-ItemProperty -Path $PolicyPath -Name 'ShellSmartScreenLevel' -Type String -Value 'Warn'
        Write-Host '[完成] 已设置为：已启用（仅警告）。' -ForegroundColor Green
    }
    'Off' {
        Set-ItemProperty -Path $PolicyPath -Name 'EnableSmartScreen' -Type DWord -Value 0
        Remove-ItemProperty -Path $PolicyPath -Name 'ShellSmartScreenLevel' -ErrorAction SilentlyContinue
        Write-Host '[完成] 已设置为：已禁用 SmartScreen（仅限离线工控机）。' -ForegroundColor Yellow
    }
    'Restore' {
        Remove-ItemProperty -Path $PolicyPath -Name 'EnableSmartScreen' -ErrorAction SilentlyContinue
        Remove-ItemProperty -Path $PolicyPath -Name 'ShellSmartScreenLevel' -ErrorAction SilentlyContinue
        Write-Host '[完成] 已恢复为系统默认（未配置）。' -ForegroundColor Green
    }
}

Write-Host '正在刷新本地组策略...'
gpupdate /force

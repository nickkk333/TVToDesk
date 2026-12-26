<#
.SYNOPSIS
    Removes the Windows Firewall rules created by Add-FirewallRules.ps1 (run as Administrator).
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$group = 'TVToDesk Host'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host '需要管理员权限：请右键“以管理员身份运行”PowerShell 后再执行本脚本。' -ForegroundColor Red
    exit 1
}

$existing = @(Get-NetFirewallRule -Group $group -ErrorAction SilentlyContinue)
if ($existing.Count -eq 0) {
    Write-Host '未找到 TVToDesk Host 防火墙规则。'
    exit 0
}
$existing | Remove-NetFirewallRule
Write-Host ("已删除 {0} 条 TVToDesk Host 防火墙规则。" -f $existing.Count) -ForegroundColor Green

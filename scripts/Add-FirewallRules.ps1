<#
.SYNOPSIS
    Adds Windows Firewall inbound rules for TVToDesk Host (run as Administrator).

.DESCRIPTION
    Opens the UDP discovery port (default 47820) and the TCP control/video/audio
    ports (default 47821-47823) for inbound traffic, restricted to the local
    subnet (-RemoteAddress LocalSubnet) on all network profiles (Domain, Private,
    Public) so it works even when Windows classifies the home Wi-Fi as Public.
    Remote access from the internet is therefore not opened by this rule.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\Add-FirewallRules.ps1
#>
[CmdletBinding()]
param(
    [int]$DiscoveryPort = 47820,
    [int]$ControlPort = 47821,
    [int]$VideoPort = 47822,
    [int]$AudioPort = 47823
)

$ErrorActionPreference = 'Stop'
$group = 'TVToDesk Host'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host '需要管理员权限：请右键“以管理员身份运行”PowerShell 后再执行本脚本。' -ForegroundColor Red
    exit 1
}

# Remove old rules from this group so the script is idempotent.
Get-NetFirewallRule -Group $group -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue

$rules = @(
    @{ Name = 'TVToDesk Host - Discovery (UDP)'; Protocol = 'UDP'; LocalPort = "$DiscoveryPort" },
    @{ Name = 'TVToDesk Host - Control (TCP)';   Protocol = 'TCP'; LocalPort = "$ControlPort" },
    @{ Name = 'TVToDesk Host - Video (TCP)';     Protocol = 'TCP'; LocalPort = "$VideoPort" },
    @{ Name = 'TVToDesk Host - Audio (TCP)';     Protocol = 'TCP'; LocalPort = "$AudioPort" }
)

foreach ($r in $rules) {
    New-NetFirewallRule `
        -DisplayName $r.Name `
        -Group $group `
        -Direction Inbound `
        -Action Allow `
        -Protocol $r.Protocol `
        -LocalPort $r.LocalPort `
        -Profile Any `
        -RemoteAddress LocalSubnet `
        -Program Any `
        -Description 'TVToDesk Host LAN remote desktop (UDP discovery / TCP control, video, audio; local subnet only).' | Out-Null
    Write-Host ("已添加规则: {0}  ({1} {2})" -f $r.Name, $r.Protocol, $r.LocalPort)
}

Write-Host ''
Write-Host '完成。仅允许本地子网访问以上端口（适用于域/专用/公用网络配置，公网不可访问）。' -ForegroundColor Green
Write-Host '如果修改过主机端端口，请用 -DiscoveryPort/-ControlPort/-VideoPort/-AudioPort 重新运行。'

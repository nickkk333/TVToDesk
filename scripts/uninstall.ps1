<#
.SYNOPSIS
    卸载 TVToDesk Host（停止托盘程序、删除快捷方式、开机自启、防火墙规则与安装目录）。

.DESCRIPTION
    默认保留 %AppData%\TVToDesk 下的配置（host.json）与日志（host.log），
    以便重新安装后电视无需重新配对；加 -RemoveData 可一并删除。
    安装在 C:\Program Files\TVToDesk 时会自动请求管理员权限（UAC）；
    当前用户安装（C:\TVToDesk）无需管理员权限。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\uninstall.ps1
    powershell -ExecutionPolicy Bypass -File scripts\uninstall.ps1 -Yes -RemoveData
#>
[CmdletBinding()]
param(
    [string]$InstallDir = '',
    [switch]$RemoveData,
    [switch]$Yes
)

$ErrorActionPreference = 'Stop'

function Test-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

$isAdmin = Test-Administrator
$scriptDirInstall = $PSScriptRoot
if (-not $InstallDir) {
    if (Test-Path -LiteralPath (Join-Path $scriptDirInstall 'TVToDesk.Host.exe')) {
        $InstallDir = $scriptDirInstall
    } else {
        $InstallDir = Join-Path $env:ProgramFiles 'TVToDesk'
    }
}
$InstallDir = $InstallDir.TrimEnd('\')
$isSystemWide = $InstallDir.StartsWith(($env:ProgramFiles.TrimEnd('\') + '\'), [StringComparison]::OrdinalIgnoreCase)

if ($isSystemWide -and -not $isAdmin) {
    Write-Host '需要管理员权限（卸载 C:\Program Files\TVToDesk），正在请求 UAC 授权…' -ForegroundColor Yellow
    $argsList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $PSCommandPath + '"'))
    if ($PSBoundParameters.ContainsKey('InstallDir') -and $InstallDir) { $argsList += @('-InstallDir', ('"' + $InstallDir + '"')) }
    if ($RemoveData) { $argsList += '-RemoveData' }
    if ($Yes) { $argsList += '-Yes' }
    try {
        $elevated = Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList $argsList -Wait -PassThru
        exit $elevated.ExitCode
    } catch {
        Write-Host '未获得管理员权限，卸载已取消。' -ForegroundColor Red
        exit 1
    }
}

try {
    if (-not $Yes) {
        $answer = Read-Host '确定要卸载 TVToDesk Host 吗？配置与日志默认保留 (y/N)'
        if ($answer -notmatch '^(y|yes|是)$') {
            Write-Host '已取消卸载。'
            exit 0
        }
    }

    Write-Host '=== 卸载 TVToDesk Host ===' -ForegroundColor Cyan
    Write-Host ("安装目录 : {0}" -f $InstallDir)

    # 1. 停止正在运行的托盘程序
    $running = @(Get-Process -Name 'TVToDesk.Host' -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) {
        Write-Host ("正在停止正在运行的 TVToDesk Host（{0} 个进程）…" -f $running.Count)
        foreach ($proc in $running) {
            try { $proc.CloseMainWindow() | Out-Null } catch { }
        }
        Start-Sleep -Milliseconds 500
        foreach ($proc in $running) {
            if (-not $proc.HasExited) { try { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue } catch { } }
        }
        for ($i = 0; $i -lt 25; $i++) {
            if (@(Get-Process -Name 'TVToDesk.Host' -ErrorAction SilentlyContinue).Count -eq 0) { break }
            if ($i -eq 5 -or $i -eq 12) {
                Get-Process -Name 'TVToDesk.Host' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            }
            Start-Sleep -Milliseconds 200
        }
    }

    # 2. 快捷方式
    $commonPrograms = [Environment]::GetFolderPath('CommonPrograms')
    $shortcuts = @(
        (Join-Path $commonPrograms 'TVToDesk Host.lnk'),
        (Join-Path $commonPrograms '卸载 TVToDesk Host.lnk'),
        (Join-Path ([Environment]::GetFolderPath('Desktop')) 'TVToDesk Host.lnk'),
        (Join-Path ([Environment]::GetFolderPath('Programs')) 'TVToDesk Host.lnk'),
        (Join-Path ([Environment]::GetFolderPath('Programs')) '卸载 TVToDesk Host.lnk')
    )
    foreach ($sc in $shortcuts) {
        if (Test-Path -LiteralPath $sc) {
            try { Remove-Item -LiteralPath $sc -Force; Write-Host ("已删除快捷方式: {0}" -f $sc) } catch { Write-Warning ("无法删除快捷方式 {0}: {1}" -f $sc, $_.Exception.Message) }
        }
    }

    # 3. 开机自启
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    try {
        Remove-ItemProperty -Path $runKey -Name 'TVToDesk Host' -ErrorAction SilentlyContinue
        Write-Host '已移除开机自启项（HKCU Run）。'
    } catch { Write-Warning ("移除开机自启失败: {0}" -f $_.Exception.Message) }

    # 4. 防火墙规则（仅管理员可删除）
    if ($isAdmin) {
        try {
            $fw = @(Get-NetFirewallRule -Group 'TVToDesk Host' -ErrorAction SilentlyContinue)
            if ($fw.Count -gt 0) {
                $fw | Remove-NetFirewallRule -ErrorAction SilentlyContinue
                Write-Host ("已删除 {0} 条防火墙规则。" -f $fw.Count)
            }
        } catch { Write-Warning ("删除防火墙规则失败: {0}" -f $_.Exception.Message) }
    } elseif ($isSystemWide) {
        Write-Warning '非管理员会话：未能删除防火墙规则组 TVToDesk Host（如有）。'
    }

    # 5. 卸载注册表项（当前用户 + 本机）
    foreach ($uninstallKey in @(
        'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TVToDeskHost',
        'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TVToDeskHost'
    )) {
        if (Test-Path -LiteralPath $uninstallKey) {
            try { Remove-Item -LiteralPath $uninstallKey -Recurse -Force; Write-Host ("已移除卸载项: {0}" -f $uninstallKey) }
            catch { if ($isAdmin) { Write-Warning ("移除卸载项失败 {0}: {1}" -f $uninstallKey, $_.Exception.Message) } }
        }
    }

    # 6. 删除安装目录
    if (Test-Path -LiteralPath $InstallDir) {
        Start-Sleep -Milliseconds 500
        $removed = $false
        for ($i = 0; $i -lt 4 -and -not $removed; $i++) {
            try {
                Remove-Item -LiteralPath $InstallDir -Recurse -Force -ErrorAction Stop
                $removed = $true
            } catch {
                Start-Sleep -Milliseconds 700
            }
        }
        if (-not $removed) {
            # 正在运行的脚本自身可能暂时占用目录，交给后台命令稍后删除。
            $cmd = 'ping -n 3 127.0.0.1 >nul & rmdir /s /q "' + $InstallDir + '"'
            Start-Process -FilePath 'cmd.exe' -ArgumentList @('/c', $cmd) -WindowStyle Hidden | Out-Null
            Write-Host '安装目录将在本窗口关闭后自动删除。' -ForegroundColor Yellow
        } else {
            Write-Host ("已删除安装目录: {0}" -f $InstallDir)
        }
    } else {
        Write-Host '安装目录不存在，已跳过。'
    }

    # 7. 配置与日志
    $dataDir = Join-Path $env:APPDATA 'TVToDesk'
    if ($RemoveData) {
        if (Test-Path -LiteralPath $dataDir) {
            try { Remove-Item -LiteralPath $dataDir -Recurse -Force; Write-Host ("已删除配置与日志: {0}" -f $dataDir) }
            catch { Write-Warning ("删除配置目录失败: {0}" -f $_.Exception.Message) }
        }
    } elseif (Test-Path -LiteralPath $dataDir) {
        Write-Host ("已保留配置与日志: {0}（重新安装后可直接沿用配对码）" -f $dataDir)
    }

    Write-Host ''
    Write-Host '=== 卸载完成 ===' -ForegroundColor Green
    exit 0
} catch {
    Write-Host ''
    Write-Host ('卸载失败: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}

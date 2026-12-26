<#
.SYNOPSIS
    安装 TVToDesk Host 到 C:\Program Files\TVToDesk 并设为托盘常驻程序。

.DESCRIPTION
    1. 停止正在运行的 TVToDesk Host；
    2. 复制 TVToDesk.Host.exe 与 uninstall.ps1 到安装目录（默认 C:\Program Files\TVToDesk）；
    3. 创建开始菜单快捷方式（TVToDesk Host / 卸载 TVToDesk Host）与桌面快捷方式；
    4. 默认写入当前用户开机自启（HKCU\...\Run -> "TVToDesk.Host.exe" --tray）；
    5. 添加 Windows 防火墙入站规则（UDP 47820 / TCP 47821-47823，允许本地子网）；
    6. 注册“应用和功能”卸载项，并启动托盘程序。

    脚本会自动请求管理员权限（UAC）。配置文件与日志保留在 %AppData%\TVToDesk。
    如果无法通过 UAC 授权（或不想安装到 Program Files），请加 -PerUser：
    不请求管理员权限，安装到 C:\TVToDesk，快捷方式/自启/卸载项注册在当前用户下，
    防火墙规则请在获得管理员权限后运行 scripts\Add-FirewallRules.ps1（或由管理员的 scripts\install.ps1 配置）。

.PARAMETER SourceDir
    包含 TVToDesk.Host.exe 的目录。默认使用脚本所在目录（安装包）或仓库的 dist\host。

.PARAMETER InstallDir
    安装目录。管理员安装默认 C:\Program Files\TVToDesk；-PerUser 默认 C:\TVToDesk。

.PARAMETER PerUser
    当前用户安装（不需要管理员权限），安装到 C:\TVToDesk。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\install.ps1
    powershell -ExecutionPolicy Bypass -File scripts\install.ps1 -PerUser
    powershell -ExecutionPolicy Bypass -File scripts\install.ps1 -NoAutoStart -NoDesktopShortcut
#>
[CmdletBinding()]
param(
    [string]$SourceDir = '',
    [string]$InstallDir = '',
    [switch]$PerUser,
    [switch]$NoDesktopShortcut,
    [switch]$NoAutoStart,
    [switch]$NoFirewall,
    [switch]$NoLaunch
)

$ErrorActionPreference = 'Stop'

function Test-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

$isAdmin = Test-Administrator

if (-not $PerUser -and -not $isAdmin) {
    Write-Host '需要管理员权限（写入 C:\Program Files、配置防火墙与卸载项），正在请求 UAC 授权…' -ForegroundColor Yellow
    $argsList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $PSCommandPath + '"'))
    if ($PSBoundParameters.ContainsKey('SourceDir') -and $SourceDir) { $argsList += @('-SourceDir', ('"' + $SourceDir + '"')) }
    if ($PSBoundParameters.ContainsKey('InstallDir') -and $InstallDir) { $argsList += @('-InstallDir', ('"' + $InstallDir + '"')) }
    foreach ($sw in @('NoDesktopShortcut', 'NoAutoStart', 'NoFirewall', 'NoLaunch')) {
        if ($PSBoundParameters.ContainsKey($sw) -and $PSBoundParameters[$sw]) { $argsList += ('-' + $sw) }
    }
    try {
        $elevated = Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList $argsList -Wait -PassThru
        exit $elevated.ExitCode
    } catch {
        Write-Host '未获得管理员权限，安装已取消。' -ForegroundColor Red
        Write-Host '可改用当前用户安装（无需管理员）：install.bat -PerUser 或 powershell -ExecutionPolicy Bypass -File install.ps1 -PerUser' -ForegroundColor Yellow
        exit 1
    }
}

function Set-RegValue {
    param([string]$Path, [string]$Name, $Value, [string]$Type = 'String')
    if ($Type -eq 'DWord') {
        New-ItemProperty -Path $Path -Name $Name -Value ([int]$Value) -PropertyType DWord -Force | Out-Null
    } else {
        New-ItemProperty -Path $Path -Name $Name -Value ([string]$Value) -PropertyType String -Force | Out-Null
    }
}

try {
    if (-not $InstallDir) {
        if ($PerUser) {
            $InstallDir = Join-Path ([System.IO.Path]::GetPathRoot($env:ProgramFiles)) 'TVToDesk'
        } else {
            $InstallDir = Join-Path $env:ProgramFiles 'TVToDesk'
        }
    }
    $InstallDir = $InstallDir.TrimEnd('\')
    $isSystemWide = $InstallDir.StartsWith(($env:ProgramFiles.TrimEnd('\') + '\'), [StringComparison]::OrdinalIgnoreCase)
    $canWriteSystem = ($isAdmin -or $isSystemWide -eq $false)
    if (-not $canWriteSystem) {
        throw "没有管理员权限，无法写入 $InstallDir。请使用 -PerUser 安装到 C:\TVToDesk，或通过 UAC 以管理员身份运行。"
    }

    if (-not $SourceDir) {
        if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'TVToDesk.Host.exe')) {
            $SourceDir = $PSScriptRoot
        } elseif (Test-Path -LiteralPath (Join-Path $PSScriptRoot '..\dist\host\TVToDesk.Host.exe')) {
            $SourceDir = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\dist\host')).Path
        } else {
            throw '未找到 TVToDesk.Host.exe。请先运行 scripts\build-all.ps1 发布主机端，或把本脚本放在 exe 所在目录后运行。'
        }
    }
    $SourceDir = (Resolve-Path -LiteralPath $SourceDir).Path
    $sourceExe = Join-Path $SourceDir 'TVToDesk.Host.exe'
    if (-not (Test-Path -LiteralPath $sourceExe)) { throw "未找到 TVToDesk.Host.exe：$sourceExe" }

    Write-Host '=== TVToDesk Host 安装 ===' -ForegroundColor Cyan
    if ($PerUser) {
        Write-Host '安装方式 : 当前用户（-PerUser，无需管理员权限）'
    } elseif ($isAdmin) {
        Write-Host '安装方式 : 管理员（所有用户）'
    }
    Write-Host ("安装目录 : {0}" -f $InstallDir)
    Write-Host ("来源文件 : {0}" -f $sourceExe)

    # 1. 停止正在运行的实例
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

    # 2. 复制程序与卸载脚本
    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
    $targetExe = Join-Path $InstallDir 'TVToDesk.Host.exe'
    $copied = $false
    for ($attempt = 1; $attempt -le 6 -and -not $copied; $attempt++) {
        try {
            Copy-Item -LiteralPath $sourceExe -Destination $targetExe -Force -ErrorAction Stop
            $copied = $true
        } catch {
            if ($attempt -eq 6) { throw "无法复制程序文件（可能仍在运行或被占用）: $($_.Exception.Message)" }
            Get-Process -Name 'TVToDesk.Host' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 600
        }
    }
    $uninstallSrc = Join-Path $PSScriptRoot 'uninstall.ps1'
    $uninstallDst = Join-Path $InstallDir 'uninstall.ps1'
    if ((Test-Path -LiteralPath $uninstallSrc) -and ((Resolve-Path -LiteralPath $uninstallSrc).Path -ne $uninstallDst)) {
        Copy-Item -LiteralPath $uninstallSrc -Destination $uninstallDst -Force
    }
    $infoSrc = Join-Path $PSScriptRoot '安装说明.txt'
    if (Test-Path -LiteralPath $infoSrc) {
        try { Copy-Item -LiteralPath $infoSrc -Destination (Join-Path $InstallDir '安装说明.txt') -Force } catch { }
    }
    Write-Host ("已复制程序 : {0} ({1:N1} MB)" -f $targetExe, ((Get-Item -LiteralPath $targetExe).Length / 1MB)) -ForegroundColor Green

    $version = (Get-Item -LiteralPath $targetExe).VersionInfo.ProductVersion
    if (-not $version) { $version = '1.0.0' }
    $version = ($version -split '\+')[0]

    # 3. 快捷方式（系统级安装写公共开始菜单，当前用户安装写当前用户开始菜单）
    $wshell = New-Object -ComObject WScript.Shell
    $commonPrograms = [Environment]::GetFolderPath('CommonPrograms')
    $userPrograms = [Environment]::GetFolderPath('Programs')
    $startMenuDir = if ($isSystemWide -and $isAdmin) { $commonPrograms } else { $userPrograms }
    New-Item -ItemType Directory -Force -Path $startMenuDir | Out-Null
    $startMenuLnk = Join-Path $startMenuDir 'TVToDesk Host.lnk'
    $lnk = $wshell.CreateShortcut($startMenuLnk)
    $lnk.TargetPath = $targetExe
    $lnk.Arguments = '--show'
    $lnk.WorkingDirectory = $InstallDir
    $lnk.IconLocation = "$targetExe,0"
    $lnk.Description = 'TVToDesk Host - 局域网远程桌面主机（显示状态窗口与配对码）'
    $lnk.Save()
    Write-Host ("已创建开始菜单快捷方式 : {0}" -f $startMenuLnk)

    if (Test-Path -LiteralPath $uninstallDst) {
        $uninstallLnkPath = Join-Path $startMenuDir '卸载 TVToDesk Host.lnk'
        $ulnk = $wshell.CreateShortcut($uninstallLnkPath)
        $ulnk.TargetPath = 'powershell.exe'
        $ulnk.Arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $uninstallDst + '"'
        $ulnk.WorkingDirectory = $InstallDir
        $ulnk.IconLocation = "$targetExe,0"
        $ulnk.Description = '卸载 TVToDesk Host'
        $ulnk.Save()
    }

    if (-not $NoDesktopShortcut) {
        $desktop = [Environment]::GetFolderPath('Desktop')
        $desktopLnk = Join-Path $desktop 'TVToDesk Host.lnk'
        $dlnk = $wshell.CreateShortcut($desktopLnk)
        $dlnk.TargetPath = $targetExe
        $dlnk.Arguments = '--show'
        $dlnk.WorkingDirectory = $InstallDir
        $dlnk.IconLocation = "$targetExe,0"
        $dlnk.Description = 'TVToDesk Host - 局域网远程桌面主机'
        $dlnk.Save()
        Write-Host ("已创建桌面快捷方式   : {0}" -f $desktopLnk)
    }

    # 4. 开机自启（当前用户）
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if (-not $NoAutoStart) {
        Set-ItemProperty -Path $runKey -Name 'TVToDesk Host' -Value ('"' + $targetExe + '" --tray')
        Write-Host '已设置开机自动启动   : 是（登录 Windows 后自动驻留托盘，可在托盘菜单中关闭）'
    } else {
        Remove-ItemProperty -Path $runKey -Name 'TVToDesk Host' -ErrorAction SilentlyContinue
        Write-Host '已设置开机自动启动   : 否（-NoAutoStart）'
    }

    # 5. 防火墙规则（按 host.json 中的端口，未配置则用默认端口）
    $discPort = 47820; $ctrlPort = 47821; $videoPort = 47822; $audioPort = 47823
    $cfgPath = Join-Path $env:APPDATA 'TVToDesk\host.json'
    if (Test-Path -LiteralPath $cfgPath) {
        try {
            $cfg = Get-Content -LiteralPath $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($cfg.discoveryPort) { $discPort = [int]$cfg.discoveryPort }
            if ($cfg.controlPort) { $ctrlPort = [int]$cfg.controlPort }
            if ($cfg.videoPort) { $videoPort = [int]$cfg.videoPort }
            if ($cfg.audioPort) { $audioPort = [int]$cfg.audioPort }
        } catch {
            Write-Warning "读取 $cfgPath 失败，将使用默认端口 47820-47823。"
        }
    }
    if ($NoFirewall) {
        Write-Host '已跳过防火墙规则配置（-NoFirewall）'
    } elseif (-not $isAdmin) {
        Write-Host '已跳过防火墙规则配置 : 当前不是管理员，无法添加入站规则。' -ForegroundColor Yellow
        Write-Host '                         电视若无法发现/连接，请以管理员身份运行 scripts\Add-FirewallRules.ps1，或运行 install.bat 走 UAC 安装。' -ForegroundColor Yellow
    } else {
        try {
            $group = 'TVToDesk Host'
            Get-NetFirewallRule -Group $group -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
            $rules = @(
                @{ Name = 'TVToDesk Host - Discovery (UDP)'; Protocol = 'UDP'; Port = "$discPort" },
                @{ Name = 'TVToDesk Host - Control (TCP)';   Protocol = 'TCP'; Port = "$ctrlPort" },
                @{ Name = 'TVToDesk Host - Video (TCP)';     Protocol = 'TCP'; Port = "$videoPort" },
                @{ Name = 'TVToDesk Host - Audio (TCP)';     Protocol = 'TCP'; Port = "$audioPort" }
            )
            foreach ($r in $rules) {
                New-NetFirewallRule -DisplayName $r.Name -Group $group -Direction Inbound -Action Allow `
                    -Protocol $r.Protocol -LocalPort $r.Port -Profile Any -RemoteAddress LocalSubnet -Program Any `
                    -Description 'TVToDesk Host LAN remote desktop (UDP discovery / TCP control, video, audio; local subnet only).' | Out-Null
            }
            Write-Host ("已配置防火墙规则     : UDP {0}，TCP {1}/{2}/{3}（仅允许本地子网访问）" -f $discPort, $ctrlPort, $videoPort, $audioPort) -ForegroundColor Green
        } catch {
            Write-Warning ("添加防火墙规则失败（不影响本机安装，但电视可能无法发现/连接）: {0}" -f $_.Exception.Message)
        }
    }

    # 6. 注册“应用和功能”卸载项（管理员安装写 HKLM，当前用户安装写 HKCU）
    try {
        if ($isSystemWide -and $isAdmin) {
            $uninstallKey = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TVToDeskHost'
        } else {
            $uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TVToDeskHost'
        }
        if (-not (Test-Path -LiteralPath $uninstallKey)) { New-Item -Path $uninstallKey -Force | Out-Null }
        $sizeKb = [int][Math]::Ceiling((Get-Item -LiteralPath $targetExe).Length / 1KB)
        Set-RegValue -Path $uninstallKey -Name 'DisplayName' -Value 'TVToDesk Host'
        Set-RegValue -Path $uninstallKey -Name 'DisplayVersion' -Value $version
        Set-RegValue -Path $uninstallKey -Name 'Publisher' -Value 'TVToDesk'
        Set-RegValue -Path $uninstallKey -Name 'InstallLocation' -Value $InstallDir
        Set-RegValue -Path $uninstallKey -Name 'DisplayIcon' -Value ($targetExe + ',0')
        if (Test-Path -LiteralPath $uninstallDst) {
            Set-RegValue -Path $uninstallKey -Name 'UninstallString' -Value ('powershell.exe -NoProfile -ExecutionPolicy Bypass -File "' + $uninstallDst + '"')
            Set-RegValue -Path $uninstallKey -Name 'QuietUninstallString' -Value ('powershell.exe -NoProfile -ExecutionPolicy Bypass -File "' + $uninstallDst + '" -Yes')
        }
        Set-RegValue -Path $uninstallKey -Name 'NoModify' -Value 1 -Type 'DWord'
        Set-RegValue -Path $uninstallKey -Name 'NoRepair' -Value 1 -Type 'DWord'
        Set-RegValue -Path $uninstallKey -Name 'EstimatedSize' -Value $sizeKb -Type 'DWord'
    } catch {
        Write-Warning ("写入卸载信息失败（不影响使用）: {0}" -f $_.Exception.Message)
    }

    # 7. 启动托盘程序
    if (-not $NoLaunch) {
        Start-Process -FilePath $targetExe -ArgumentList '--tray' -WorkingDirectory $InstallDir
        Write-Host '已启动 TVToDesk Host : 程序正在系统托盘区运行（右下角，可能需要点击 ^ 展开）。' -ForegroundColor Green
    }

    Write-Host ''
    Write-Host '=== 安装完成 ===' -ForegroundColor Green
    Write-Host ("程序位置     : {0}" -f $targetExe)
    Write-Host ("版本         : {0}" -f $version)
    Write-Host ("配置文件     : {0}" -f (Join-Path $env:APPDATA 'TVToDesk\host.json'))
    Write-Host ("运行日志     : {0}" -f (Join-Path $env:APPDATA 'TVToDesk\host.log'))
    Write-Host '查看配对码   : 双击托盘图标，或右键托盘图标 → “显示状态窗口”'
    Write-Host '卸载         : Windows 设置 → 应用 → 已安装的应用 → TVToDesk Host，或运行 uninstall.ps1'
    exit 0
} catch {
    Write-Host ''
    Write-Host ('安装失败: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}

<#
.SYNOPSIS
    Builds TVToDesk Host (Windows single-file exe) and the Android TV APK, then
    copies the artifacts into dist\.

.DESCRIPTION
    Requirements:
      * .NET 8 SDK (dotnet in PATH, or pass -DotnetExe)
      * JDK 17 (JAVA_HOME or javac in PATH)
      * Android SDK with platform 34 and build-tools 34.0.0
        (ANDROID_HOME / ANDROID_SDK_ROOT, or android\local.properties)
      * Gradle wrapper files under android\ (already in the repository)

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\build-all.ps1
    powershell -ExecutionPolicy Bypass -File scripts\build-all.ps1 -DotnetExe 'C:\Tools\dotnet\dotnet.exe'
#>
[CmdletBinding()]
param(
    [string]$DotnetExe = 'dotnet',
    [string]$Version = '1.0.0',
    [switch]$SkipAndroid,
    [switch]$SkipHost
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$hostProj = Join-Path $root 'host\TVToDesk.Host\TVToDesk.Host.csproj'
$androidDir = Join-Path $root 'android'
New-Item -ItemType Directory -Force -Path $dist | Out-Null

if (-not $SkipHost) {
    Write-Host '=== Publishing TVToDesk Host (win-x64, self-contained single file) ===' -ForegroundColor Cyan
    $hostOut = Join-Path $dist 'host'
    if (Test-Path $hostOut) { Remove-Item $hostOut -Recurse -Force }
    & $DotnetExe publish $hostProj -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
        -o $hostOut --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
    $exe = Join-Path $hostOut 'TVToDesk.Host.exe'
    $zip = Join-Path $dist "TVToDesk-Host-$Version-win-x64.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    $stage = Join-Path $env:TEMP ("tvtodesk-pack-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $stage | Out-Null
    try {
        Copy-Item -LiteralPath $exe -Destination $stage
        foreach ($name in @('install.ps1', 'install.bat', 'uninstall.ps1', 'uninstall.bat', '安装说明.txt')) {
            $src = Join-Path $PSScriptRoot $name
            if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination $stage }
        }
        Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
    } finally {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    }
    Write-Host ("Host: {0} ({1:N1} MB)" -f $exe, ((Get-Item $exe).Length / 1MB)) -ForegroundColor Green
    Write-Host ("Zip : {0} ({1:N1} MB, 解压后运行 install.bat 可安装到 C:\Program Files\TVToDesk)" -f $zip, ((Get-Item $zip).Length / 1MB)) -ForegroundColor Green
}

if (-not $SkipAndroid) {
    Write-Host '=== Building Android TV APK (release) ===' -ForegroundColor Cyan
    Push-Location $androidDir
    try {
        & (Join-Path $androidDir 'gradlew.bat') assembleRelease --no-daemon --console=plain
        if ($LASTEXITCODE -ne 0) { throw "Gradle build failed with exit code $LASTEXITCODE" }
    } finally {
        Pop-Location
    }
    $apkSrc = Join-Path $androidDir 'app\build\outputs\apk\release\app-release.apk'
    if (-not (Test-Path $apkSrc)) { throw "APK not found: $apkSrc" }
    $apkDst = Join-Path $dist "TVToDesk-$Version.apk"
    Copy-Item $apkSrc $apkDst -Force
    Write-Host ("APK : {0} ({1:N1} KB)" -f $apkDst, ((Get-Item $apkDst).Length / 1KB)) -ForegroundColor Green
}

Write-Host 'Build finished. Artifacts are in dist\.' -ForegroundColor Green

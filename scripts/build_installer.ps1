<#
.SYNOPSIS
  构建并打包 Genius Battery Windows 托盘应用的 NSIS 安装包。

.DESCRIPTION
  先 dotnet build 托盘项目（net48），再调用 makensis 生成
  dist\genius-battery-tray-v<version>-setup.exe。
  需要本机已安装 NSIS（makensis.exe 在 PATH 中、Program Files 默认目录，
  或用环境变量 MAKENSIS 指定完整路径）。

.PARAMETER Version
  写入安装包与「应用和功能」的版本号（通常传 tag 去掉 v，如 0.3.0）。

.PARAMETER Configuration
  dotnet 构建配置，默认 Release。

.EXAMPLE
  .\scripts\build_installer.ps1 -Version 0.3.0
#>
param(
    [string]$Version = '0.0.0',
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Find-Makensis {
    if ($env:MAKENSIS -and (Test-Path $env:MAKENSIS)) { return $env:MAKENSIS }
    $candidates = @()
    $pf86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    $pf = [Environment]::GetEnvironmentVariable('ProgramFiles')
    if ($pf86) { $candidates += (Join-Path $pf86 'NSIS\makensis.exe') }
    if ($pf) { $candidates += (Join-Path $pf 'NSIS\makensis.exe') }
    $cmd = Get-Command makensis -ErrorAction SilentlyContinue
    if ($cmd) { $candidates += $cmd.Source }
    foreach ($p in $candidates) {
        if ($p -and (Test-Path $p)) { return $p }
    }
    throw '找不到 makensis.exe：请先安装 NSIS 3（https://nsis.sourceforge.io/）或用环境变量 MAKENSIS 指定路径'
}

Push-Location $root
try {
    # Version 同时写入程序集版本（运行时检查更新用它比较新旧版本）与安装器版本
    dotnet build (Join-Path $root 'tray\BloodBarTray.csproj') -c $Configuration -p:Version=$Version
    if ($LASTEXITCODE -ne 0) { throw "dotnet build 失败（退出码 $LASTEXITCODE）" }

    $dist = Join-Path $root 'dist'
    if (-not (Test-Path $dist)) { New-Item -ItemType Directory -Path $dist | Out-Null }

    $makensis = Find-Makensis
    & $makensis "/DVERSION=$Version" 'scripts\installer.nsi'
    if ($LASTEXITCODE -ne 0) { throw "makensis 失败（退出码 $LASTEXITCODE）" }

    $out = Join-Path $dist "genius-battery-tray-v$Version-setup.exe"
    if (-not (Test-Path $out)) { throw "未生成安装包：$out" }
    $size = (Get-Item $out).Length
    Write-Host ("安装包已生成: {0} ({1:N0} 字节)" -f $out, $size)
} finally {
    Pop-Location
}

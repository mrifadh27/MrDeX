<#
.SYNOPSIS
  Builds the Windows app and packages it: self-contained publish, portable ZIP and (when Inno Setup is installed) the installer.

.PARAMETER Version
  Version without a leading "v", for example 1.0.0 or 1.0.0-rc.1. Default 1.0.0-dev.

.PARAMETER OutputDirectory
  Where the artifacts are written. Default: dist.

.PARAMETER SkipScrcpy
  Build without bundling scrcpy (only for development: the program then reports that scrcpy is missing).

.PARAMETER SkipInstaller
  Do not build the installer even if Inno Setup is available.
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0.0-dev',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\dist'),
    [switch]$SkipScrcpy,
    [switch]$SkipInstaller
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$Version = $Version.TrimStart('v')
if ($Version -notmatch '^\d+\.\d+\.\d+([-.][0-9A-Za-z.-]+)?$') { throw "Not a usable version: $Version" }

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$out = (Resolve-Path $OutputDirectory).Path
$app = Join-Path $out 'app'
if (Test-Path $app) { Remove-Item $app -Recurse -Force }

function Invoke-Checked([string]$what, [scriptblock]$command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$what failed with exit code $LASTEXITCODE" }
}

# 1. The app. Self-contained so nothing has to be installed first; not trimmed, because WPF does not support trimming.
Invoke-Checked 'dotnet publish' {
    dotnet publish (Join-Path $repo 'windows\src\MrDeX.App\MrDeX.App.csproj') -c Release -r win-x64 --self-contained true `
        -p:Version=$Version -p:PublishTrimmed=false -p:DebugType=none -p:DebugSymbols=false -o $app
}

# 2. scrcpy (pinned and verified by fetch-scrcpy.ps1)
if (-not $SkipScrcpy) {
    & (Join-Path $PSScriptRoot 'fetch-scrcpy.ps1') -Destination (Join-Path $app 'scrcpy')
    if (-not $?) { throw 'fetch-scrcpy.ps1 failed' }
    # The Apache-2.0 text travels with the scrcpy files (the archive's own notices, if any, were copied with it).
    Copy-Item (Join-Path $repo 'LICENSE') (Join-Path $app 'scrcpy\LICENSE-Apache-2.0.txt') -Force
    # MANIFEST.sha256 must list every file, so it is regenerated after the licence copy above.
    $destFull = (Resolve-Path (Join-Path $app 'scrcpy')).Path.TrimEnd('\')
    $lines = Get-ChildItem -LiteralPath $destFull -Recurse -File | Where-Object { $_.Name -ne 'MANIFEST.sha256' } | Sort-Object FullName | ForEach-Object {
        $relative = $_.FullName.Substring($destFull.Length + 1).Replace('\', '/')
        "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $relative"
    }
    [System.IO.File]::WriteAllLines((Join-Path $destFull 'MANIFEST.sha256'), [string[]]$lines, (New-Object System.Text.UTF8Encoding($false)))
}

# 3. Documents that must ship with the binaries
foreach ($doc in 'LICENSE', 'NOTICE', 'THIRD_PARTY_NOTICES.md', 'README.md') {
    Copy-Item (Join-Path $repo $doc) $app -Force
}

# 4. Portable ZIP: the same files plus portable.flag, which makes the app keep its data in .\data instead of %LOCALAPPDATA%
$portableRoot = Join-Path $out 'portable'
if (Test-Path $portableRoot) { Remove-Item $portableRoot -Recurse -Force }
$portableApp = Join-Path $portableRoot 'MrDeX'
Copy-Item $app $portableApp -Recurse
Set-Content -LiteralPath (Join-Path $portableApp 'portable.flag') -Value 'MrDeX keeps its settings in the data folder next to this file.' -Encoding ascii
$zipPath = Join-Path $out "MrDeX-Windows-Portable-v$Version.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path $portableApp -DestinationPath $zipPath
Remove-Item $portableRoot -Recurse -Force
Write-Host "Portable ZIP: $zipPath"

# 5. Installer (per-user, no administrator rights)
if (-not $SkipInstaller) {
    $iscc = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if (-not $iscc) {
        foreach ($candidate in "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") {
            if (Test-Path $candidate) { $iscc = Get-Item $candidate; break }
        }
    }
    if ($iscc) {
        $isccPath = if ($iscc -is [System.Management.Automation.ApplicationInfo]) { $iscc.Source } else { $iscc.FullName }
        Invoke-Checked 'Inno Setup' { & $isccPath "/DAppVersion=$Version" "/DSourceDir=$app" "/O$out" (Join-Path $repo 'installer\MrDeX.iss') }
        Write-Host "Installer: $(Join-Path $out "MrDeX-Windows-Setup-v$Version.exe")"
    }
    else {
        Write-Warning 'Inno Setup 6 was not found, so no installer was built. Install it (choco install innosetup) or pass -SkipInstaller.'
    }
}

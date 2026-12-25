<#
.SYNOPSIS
  Downloads the pinned scrcpy release, verifies it against streaming/scrcpy.lock.json and unpacks it for bundling.

.DESCRIPTION
  Fails closed: if the lock file has no SHA-256, or the download does not match it, nothing is unpacked.
  The destination gets the scrcpy files plus VERSION and MANIFEST.sha256 (sha256sum format); the Windows app checks that
  manifest every time it starts.

.PARAMETER Destination
  Folder that receives the files (created, or emptied if it exists). Default: streaming/bundle/scrcpy.

.PARAMETER ComputeHash
  Maintainer mode: download the archive and print its SHA-256 so it can be compared with the upstream release page and then
  written into the lock file by hand. Unpacks nothing.
#>
[CmdletBinding()]
param(
    [string]$Destination = (Join-Path $PSScriptRoot '..\streaming\bundle\scrcpy'),
    [switch]$ComputeHash
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$lockPath = Join-Path $PSScriptRoot '..\streaming\scrcpy.lock.json'
$lock = Get-Content -LiteralPath $lockPath -Raw | ConvertFrom-Json

if ($lock.url -notmatch '^https://github\.com/Genymobile/scrcpy/releases/download/') {
    throw "The lock file points somewhere other than the upstream scrcpy releases: $($lock.url)"
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) ("mrdex-scrcpy-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $zip = Join-Path $work 'scrcpy.zip'
    Write-Host "Downloading $($lock.url)"
    Invoke-WebRequest -Uri $lock.url -OutFile $zip -UseBasicParsing
    $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()

    if ($ComputeHash) {
        Write-Host "SHA-256 of the downloaded archive: $actual"
        Write-Host 'Compare it with the checksum on the upstream release page before writing it into streaming/scrcpy.lock.json.'
        return
    }

    if ([string]::IsNullOrWhiteSpace($lock.sha256)) {
        throw 'streaming/scrcpy.lock.json has no sha256, so the download cannot be trusted. Run this script with -ComputeHash, compare the value with the upstream release page, and record it in the lock file.'
    }

    if ($actual -ne $lock.sha256.Trim().ToLowerInvariant()) {
        throw "The downloaded archive does not match the pinned hash.`n  expected: $($lock.sha256)`n  actual:   $actual"
    }

    $unpacked = Join-Path $work 'unpacked'
    Expand-Archive -LiteralPath $zip -DestinationPath $unpacked

    # The archive has one top-level folder; find the folder that holds scrcpy.exe and adb.exe.
    $exe = Get-ChildItem -LiteralPath $unpacked -Recurse -Filter 'scrcpy.exe' | Select-Object -First 1
    if (-not $exe) { throw 'scrcpy.exe was not found in the archive.' }
    $source = $exe.Directory.FullName
    if (-not (Test-Path -LiteralPath (Join-Path $source 'adb.exe'))) { throw 'adb.exe was not found next to scrcpy.exe in the archive.' }

    if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Recurse -Force }
    New-Item -ItemType Directory -Path $Destination | Out-Null
    Copy-Item -Path (Join-Path $source '*') -Destination $Destination -Recurse

    Set-Content -LiteralPath (Join-Path $Destination 'VERSION') -Value $lock.version -Encoding ascii -NoNewline

    $destFull = (Resolve-Path -LiteralPath $Destination).Path.TrimEnd('\')
    $lines = Get-ChildItem -LiteralPath $destFull -Recurse -File |
        Where-Object { $_.Name -ne 'MANIFEST.sha256' } |
        Sort-Object FullName |
        ForEach-Object {
            $relative = $_.FullName.Substring($destFull.Length + 1).Replace('\', '/')
            $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            "$hash  $relative"
        }
    # sha256sum format: 64 hex characters, two spaces, relative path (the app reads exactly this)
    [System.IO.File]::WriteAllLines((Join-Path $destFull 'MANIFEST.sha256'), [string[]]$lines, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "scrcpy $($lock.version) is ready in $destFull ($($lines.Count) files listed in MANIFEST.sha256)."
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

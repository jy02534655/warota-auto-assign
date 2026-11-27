# Deploy WarotaAutoAssign.dll to the BepInEx plugin folder.
# This file is pure ASCII on purpose: Windows PowerShell 5.1 reads .ps1 files
# without a BOM using the system ANSI code page, which corrupts non-ASCII paths.
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File .\deploy.ps1
#   powershell -ExecutionPolicy Bypass -File .\deploy.ps1 -TargetDir "D:\test-plugins"
#
# The source path is derived from $PSScriptRoot, so it works even when the
# repository lives under a non-ASCII path such as "E:\<Chinese name>".

param(
    [string]$TargetDir = "F:\Steam\steamapps\common\WarotaDemonKingCastle\BepInEx\plugins"
)

$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$projectDir = Join-Path $root "WarotaAutoAssign"
$sourceDir = Join-Path $projectDir "bin\Debug\net6.0"
$sourceDll = Join-Path $sourceDir "WarotaAutoAssign.dll"
$sourcePdb = Join-Path $sourceDir "WarotaAutoAssign.pdb"
$targetDll = Join-Path $TargetDir "WarotaAutoAssign.dll"
$targetPdb = Join-Path $TargetDir "WarotaAutoAssign.pdb"

Write-Host "Repo root : $root"
Write-Host "Source dir: $sourceDir"
Write-Host "Target dir: $TargetDir"

# The DLL is locked while the game is running, so stop early with a clear message.
$game = Get-Process -Name "Warota" -ErrorAction SilentlyContinue
if ($game) {
    Write-Host "[FAIL] Warota.exe is still running. Close the game completely, then run this script again." -ForegroundColor Red
    exit 1
}

# Fall back to the newest build output if the configuration folder changed.
if (!(Test-Path $sourceDll)) {
    $found = Get-ChildItem -Path (Join-Path $projectDir "bin") -Recurse -Filter "WarotaAutoAssign.dll" -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1

    if ($found) {
        $sourceDll = $found.FullName
        $sourcePdb = [System.IO.Path]::ChangeExtension($sourceDll, ".pdb")
        Write-Host "[WARN] Expected path missing, using newest build: $sourceDll" -ForegroundColor Yellow
    }
    else {
        Write-Host "[FAIL] Build output not found under: $projectDir\bin" -ForegroundColor Red
        Write-Host "Run: dotnet build `"$projectDir\WarotaAutoAssign.csproj`"" -ForegroundColor Yellow
        exit 1
    }
}

if (!(Test-Path $TargetDir)) {
    Write-Host "[FAIL] Target folder not found: $TargetDir" -ForegroundColor Red
    exit 1
}

# Use the .NET API directly so the copy does not depend on cmdlet wrappers.
try {
    [System.IO.File]::Copy($sourceDll, $targetDll, $true)
    if (Test-Path $sourcePdb) {
        [System.IO.File]::Copy($sourcePdb, $targetPdb, $true)
    }
}
catch {
    Write-Host "[FAIL] Copy failed: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "Try running this script as Administrator, or copy the file manually." -ForegroundColor Yellow
    exit 1
}

# Compare hashes so a silent partial copy cannot slip through.
$sourceHash = (Get-FileHash $sourceDll -Algorithm SHA256).Hash
$targetHash = (Get-FileHash $targetDll -Algorithm SHA256).Hash
$sourceInfo = Get-Item $sourceDll
$targetInfo = Get-Item $targetDll

Write-Host ""
Write-Host "Source: $($sourceInfo.Length) bytes  $($sourceInfo.LastWriteTime)  $sourceHash"
Write-Host "Target: $($targetInfo.Length) bytes  $($targetInfo.LastWriteTime)  $targetHash"

if ($sourceHash -ne $targetHash) {
    Write-Host "[FAIL] Hash mismatch after copy." -ForegroundColor Red
    exit 1
}

Write-Host "[OK] Deployed WarotaAutoAssign.dll" -ForegroundColor Green
Write-Host "Now start the game and press F10. Expected panel title (Chinese) is shown in the README."
exit 0

<#
.SYNOPSIS
    Builds WorldOrogenToWorldBox.Mod (net48) against your local Steam WorldBox 0.51.x + NeoModLoader
    installation, runs WorldOrogenCore.Tests, deploys cleanly to <GameDir>\Mods\WorldOrogenToWorldBox\,
    and clears stale NML CompiledMods cache.

.NOTES
    Windows PowerShell 5.1+ compatible (no PowerShell 7-only operators).

.EXAMPLE
    .\scripts\build-and-deploy.ps1 -GameDir "C:\Program Files (x86)\Steam\steamapps\common\worldbox"
#>
[CmdletBinding()]
param(
    [string]$GameDir = $env:WORLDBOX_DIR,
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot

# 1. Resolve WorldBox directory
if (-not $GameDir) {
    $candidates = @(
        "C:\Program Files (x86)\Steam\steamapps\common\worldbox",
        "D:\SteamLibrary\steamapps\common\worldbox",
        "E:\SteamLibrary\steamapps\common\worldbox"
    )
    foreach ($c in $candidates) {
        if (Test-Path (Join-Path $c "worldbox.exe")) {
            $GameDir = $c
            break
        }
    }
}

if (-not $GameDir -or -not (Test-Path (Join-Path $GameDir "worldbox.exe"))) {
    Write-Error "Could not locate worldbox.exe. Set WORLDBOX_DIR or pass -GameDir."
    exit 1
}

# 2. Warn if WorldBox is currently running
$wbProc = Get-Process -Name "worldbox" -ErrorAction SilentlyContinue
if ($wbProc) {
    Write-Warning "WorldBox appears to be running (PID: $($wbProc.Id -join ', ')). Close the game before replacing mod DLLs if file locks occur."
}

# 3. Run core tests unless skipped
if (-not $SkipTests) {
    Write-Host "=== Running WorldOrogenCore.Tests ($Configuration) ===" -ForegroundColor Cyan
    $testProj = Join-Path $repoRoot "tests\WorldOrogenCore.Tests\WorldOrogenCore.Tests.csproj"
    & dotnet test $testProj -c $Configuration
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Unit tests failed. Aborting deploy."
        exit $LASTEXITCODE
    }
}

# 4. Build WorldOrogenToWorldBox.Mod (net48)
Write-Host "=== Building WorldOrogenToWorldBox.Mod ($Configuration) ===" -ForegroundColor Cyan
$modProj = Join-Path $repoRoot "src\WorldOrogenToWorldBox.Mod\WorldOrogenToWorldBox.Mod.csproj"
& dotnet build $modProj -c $Configuration "-p:GameDir=$GameDir"
if ($LASTEXITCODE -ne 0) {
    Write-Error "Mod build failed."
    exit $LASTEXITCODE
}

$buildOut = Join-Path $repoRoot "src\WorldOrogenToWorldBox.Mod\bin\$Configuration"
$modDll = Join-Path $buildOut "WorldOrogenToWorldBox.dll"
$coreDll = Join-Path $buildOut "WorldOrogenCore.dll"

if (-not (Test-Path $modDll) -or -not (Test-Path $coreDll)) {
    Write-Error "Expected build outputs missing in '$buildOut'."
    exit 1
}

# 5. Deploy to <GameDir>\Mods\WorldOrogenToWorldBox\
$deployDir = Join-Path $GameDir "Mods\WorldOrogenToWorldBox"
$deployLib = Join-Path $deployDir "lib"
$deployLocales = Join-Path $deployDir "Locales"
$deployImports = Join-Path $deployDir "Imports"

New-Item -ItemType Directory -Force -Path $deployDir | Out-Null
New-Item -ItemType Directory -Force -Path $deployLib | Out-Null
New-Item -ItemType Directory -Force -Path $deployLocales | Out-Null
New-Item -ItemType Directory -Force -Path $deployImports | Out-Null

# Ensure WorldOrogenCore.dll is NEVER left at mod root (NML treats every root *.dll as a mod).
$staleRootCore = Join-Path $deployDir "WorldOrogenCore.dll"
if (Test-Path $staleRootCore) {
    Remove-Item $staleRootCore -Force
}
$staleRootCorePdb = Join-Path $deployDir "WorldOrogenCore.pdb"
if (Test-Path $staleRootCorePdb) {
    Remove-Item $staleRootCorePdb -Force
}

Copy-Item $modDll -Destination $deployDir -Force
$modPdb = Join-Path $buildOut "WorldOrogenToWorldBox.pdb"
if (Test-Path $modPdb) {
    Copy-Item $modPdb -Destination $deployDir -Force
}

Copy-Item $coreDll -Destination $deployLib -Force
$corePdb = Join-Path $buildOut "WorldOrogenCore.pdb"
if (Test-Path $corePdb) {
    Copy-Item $corePdb -Destination $deployLib -Force
}

Copy-Item (Join-Path $repoRoot "src\WorldOrogenToWorldBox.Mod\mod.json") -Destination $deployDir -Force
Copy-Item (Join-Path $repoRoot "src\WorldOrogenToWorldBox.Mod\icon.png") -Destination $deployDir -Force
Copy-Item (Join-Path $repoRoot "src\WorldOrogenToWorldBox.Mod\Locales\*.json") -Destination $deployLocales -Force

# 6. Clear stale NML CompiledMods cache for this mod
$compiledModsDir = Join-Path $GameDir "worldbox_Data\StreamingAssets\mods\NML\CompiledMods"
if (Test-Path $compiledModsDir) {
    $stale = Get-ChildItem -Path $compiledModsDir -Filter "*WorldOrogenToWorldBox*" -ErrorAction SilentlyContinue
    foreach ($f in $stale) {
        Write-Host "Removing stale NML cache: $($f.FullName)" -ForegroundColor Yellow
        Remove-Item $f.FullName -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ""
Write-Host "Deployed WorldOrogenToWorldBox successfully to: $deployDir" -ForegroundColor Green
Write-Host "  Root : WorldOrogenToWorldBox.dll, mod.json, icon.png, Locales\, Imports\"
Write-Host "  lib\ : WorldOrogenCore.dll"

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

if (-not (Test-Path $modDll)) {
    Write-Error "Expected build output missing in '$buildOut'."
    exit 1
}

# 5. Deploy to <GameDir>\Mods\WorldOrogenToWorldBox\
$deployDir = Join-Path $GameDir "Mods\WorldOrogenToWorldBox"
$deployLib = Join-Path $deployDir "lib"
$deployLocales = Join-Path $deployDir "Locales"
$deployImports = Join-Path $deployDir "Imports"
$deployAssets = Join-Path $deployDir "Assets"

New-Item -ItemType Directory -Force -Path $deployDir | Out-Null
New-Item -ItemType Directory -Force -Path $deployLocales | Out-Null
New-Item -ItemType Directory -Force -Path $deployImports | Out-Null
New-Item -ItemType Directory -Force -Path $deployAssets | Out-Null

# Clean up any stale WorldOrogenCore.dll / lib\ left by previous deployments
# (WorldOrogenCore is now compiled inline into the single self-contained mod DLL).
$staleFiles = @(
    (Join-Path $deployDir "WorldOrogenCore.dll"),
    (Join-Path $deployDir "WorldOrogenCore.pdb"),
    (Join-Path $deployLib "WorldOrogenCore.dll"),
    (Join-Path $deployLib "WorldOrogenCore.pdb")
)
foreach ($staleFile in $staleFiles) {
    if (Test-Path $staleFile) {
        Remove-Item $staleFile -Force
    }
}
if ((Test-Path $deployLib) -and ((Get-ChildItem -Path $deployLib -Force | Measure-Object).Count -eq 0)) {
    Remove-Item $deployLib -Force
}

Copy-Item $modDll -Destination $deployDir -Force
$modPdb = Join-Path $buildOut "WorldOrogenToWorldBox.pdb"
if (Test-Path $modPdb) {
    Copy-Item $modPdb -Destination $deployDir -Force
}

Copy-Item (Join-Path $repoRoot "src\WorldOrogenToWorldBox.Mod\mod.json") -Destination $deployDir -Force
Copy-Item (Join-Path $repoRoot "src\WorldOrogenToWorldBox.Mod\icon.png") -Destination $deployDir -Force
Copy-Item (Join-Path $repoRoot "src\WorldOrogenToWorldBox.Mod\Locales\*.json") -Destination $deployLocales -Force
$assetsSrc = Join-Path $repoRoot "src\WorldOrogenToWorldBox.Mod\Assets\orogeny_loading.png"
if (Test-Path $assetsSrc) {
    Copy-Item $assetsSrc -Destination $deployAssets -Force
}

$updaterCfg = Join-Path $deployDir "updater_config.json"
if (-not (Test-Path $updaterCfg)) {
    @{ sourceDirectory = $repoRoot } | ConvertTo-Json | Set-Content -Path $updaterCfg -Encoding UTF8
}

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
Write-Host "  Root : WorldOrogenToWorldBox.dll (self-contained), mod.json, icon.png, Assets\, Locales\, Imports\"

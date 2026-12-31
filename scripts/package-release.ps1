<#
.SYNOPSIS
    Packages WorldOrogenToWorldBox release ZIPs into dist\:
      1. WorldOrogenToWorldBox-v<version>-compiled.zip (COMPILED_NEOMOD: DLL + lib\WorldOrogenCore.dll)
      2. WorldOrogenToWorldBox-v<version>-source.zip   (NEOMOD: combined Code\*.cs compiled by NML)
    Writes SHA-256 checksums to dist\SHA256SUMS.txt.

.NOTES
    Windows PowerShell 5.1+ compatible (no PowerShell 7-only operators).

.EXAMPLE
    .\scripts\package-release.ps1 -GameDir "C:\Program Files (x86)\Steam\steamapps\common\worldbox"
#>
[CmdletBinding()]
param(
    [string]$GameDir = $env:WORLDBOX_DIR,
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipCompiled
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$modDir = Join-Path $repoRoot "src\WorldOrogenToWorldBox.Mod"
$coreDir = Join-Path $repoRoot "src\WorldOrogenCore"
$modJsonPath = Join-Path $modDir "mod.json"

$modJson = Get-Content -Path $modJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
$version = $modJson.version
if (-not $version) {
    $version = "0.1.0"
}

$distDir = Join-Path $repoRoot "dist"
$stageRoot = Join-Path $distDir "_stage"
if (Test-Path $stageRoot) {
    Remove-Item $stageRoot -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

$producedZips = New-Object System.Collections.Generic.List[string]

# 1. Source package (NEOMOD — works even without building against proprietary WorldBox DLLs)
Write-Host "=== Packaging NEOMOD source ZIP (v$version) ===" -ForegroundColor Cyan
$srcStage = Join-Path $stageRoot "source\WorldOrogenToWorldBox"
$srcCode = Join-Path $srcStage "Code"
$srcCoreOut = Join-Path $srcCode "Core"
$srcModOut = Join-Path $srcCode "Mod"
$srcLocales = Join-Path $srcStage "Locales"

New-Item -ItemType Directory -Force -Path $srcCoreOut | Out-Null
New-Item -ItemType Directory -Force -Path $srcModOut | Out-Null
New-Item -ItemType Directory -Force -Path $srcLocales | Out-Null

Copy-Item $modJsonPath -Destination $srcStage -Force
Copy-Item (Join-Path $modDir "icon.png") -Destination $srcStage -Force
Copy-Item (Join-Path $modDir "Locales\*.json") -Destination $srcLocales -Force

# Copy WorldOrogenCore .cs files preserving relative structure (skip bin/obj)
$coreFiles = Get-ChildItem -Path $coreDir -Recurse -Filter "*.cs" | Where-Object {
    $_.FullName -notmatch '\\(bin|obj)\\'
}
foreach ($f in $coreFiles) {
    $rel = $f.FullName.Substring($coreDir.Length).TrimStart('\', '/')
    $dest = Join-Path $srcCoreOut $rel
    $destParent = Split-Path -Parent $dest
    if (-not (Test-Path $destParent)) {
        New-Item -ItemType Directory -Force -Path $destParent | Out-Null
    }
    Copy-Item $f.FullName -Destination $dest -Force
}

# Copy Mod .cs files preserving relative structure (skip bin/obj)
$modCodeRoot = Join-Path $modDir "Code"
$modFiles = Get-ChildItem -Path $modCodeRoot -Recurse -Filter "*.cs" | Where-Object {
    $_.FullName -notmatch '\\(bin|obj)\\'
}
foreach ($f in $modFiles) {
    $rel = $f.FullName.Substring($modCodeRoot.Length).TrimStart('\', '/')
    $dest = Join-Path $srcModOut $rel
    $destParent = Split-Path -Parent $dest
    if (-not (Test-Path $destParent)) {
        New-Item -ItemType Directory -Force -Path $destParent | Out-Null
    }
    Copy-Item $f.FullName -Destination $dest -Force
}

$sourceZip = Join-Path $distDir "WorldOrogenToWorldBox-v$version-source.zip"
if (Test-Path $sourceZip) { Remove-Item $sourceZip -Force }
Compress-Archive -Path $srcStage -DestinationPath $sourceZip -CompressionLevel Optimal
$producedZips.Add($sourceZip)

# 2. Compiled package (COMPILED_NEOMOD — requires WorldBox + NML assemblies on Windows)
if (-not $SkipCompiled) {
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
        Write-Warning "Skipping compiled ZIP because WorldBox directory was not found. Pass -GameDir or set WORLDBOX_DIR."
    } else {
        Write-Host "=== Building & Packaging COMPILED_NEOMOD ZIP (v$version) ===" -ForegroundColor Cyan
        $modProj = Join-Path $modDir "WorldOrogenToWorldBox.Mod.csproj"
        & dotnet build $modProj -c $Configuration "-p:GameDir=$GameDir"
        if ($LASTEXITCODE -ne 0) {
            Write-Error "Compiled mod build failed."
            exit $LASTEXITCODE
        }

        $buildOut = Join-Path $modDir "bin\$Configuration"
        $binStage = Join-Path $stageRoot "compiled\WorldOrogenToWorldBox"
        $binLib = Join-Path $binStage "lib"
        $binLocales = Join-Path $binStage "Locales"

        New-Item -ItemType Directory -Force -Path $binStage | Out-Null
        New-Item -ItemType Directory -Force -Path $binLib | Out-Null
        New-Item -ItemType Directory -Force -Path $binLocales | Out-Null

        Copy-Item (Join-Path $buildOut "WorldOrogenToWorldBox.dll") -Destination $binStage -Force
        $modPdb = Join-Path $buildOut "WorldOrogenToWorldBox.pdb"
        if (Test-Path $modPdb) { Copy-Item $modPdb -Destination $binStage -Force }

        Copy-Item (Join-Path $buildOut "WorldOrogenCore.dll") -Destination $binLib -Force
        $corePdb = Join-Path $buildOut "WorldOrogenCore.pdb"
        if (Test-Path $corePdb) { Copy-Item $corePdb -Destination $binLib -Force }

        Copy-Item $modJsonPath -Destination $binStage -Force
        Copy-Item (Join-Path $modDir "icon.png") -Destination $binStage -Force
        Copy-Item (Join-Path $modDir "Locales\*.json") -Destination $binLocales -Force

        $compiledZip = Join-Path $distDir "WorldOrogenToWorldBox-v$version-compiled.zip"
        if (Test-Path $compiledZip) { Remove-Item $compiledZip -Force }
        Compress-Archive -Path $binStage -DestinationPath $compiledZip -CompressionLevel Optimal
        $producedZips.Add($compiledZip)
    }
}

# Clean temporary staging directory
if (Test-Path $stageRoot) {
    Remove-Item $stageRoot -Recurse -Force
}

# 3. Write SHA-256 checksums
$sumLines = New-Object System.Collections.Generic.List[string]
foreach ($zip in $producedZips) {
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash.ToLowerInvariant()
    $name = Split-Path -Leaf $zip
    $line = "$hash  $name"
    $sumLines.Add($line)
    Write-Host $line -ForegroundColor Green
}

$sumFile = Join-Path $distDir "SHA256SUMS.txt"
$sumLines | Set-Content -Path $sumFile -Encoding UTF8
Write-Host "`nChecksums written to: $sumFile"

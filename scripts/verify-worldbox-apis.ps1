<#
.SYNOPSIS
    Audits the local Windows Steam WorldBox (0.51.x) and NeoModLoader assemblies using ilspycmd
    to verify exact API signatures, SavedMap fields, tile/biome IDs, mineral/flora building IDs,
    wildlife spawn signatures, and WorldLaws IDs before implementing Phase 4 (mod integration).

.PARAMETER GameDir
    Path to the WorldBox installation folder (containing worldbox.exe).
    Defaults to $env:WORLDBOX_DIR or common Steam install locations.

.PARAMETER OutDir
    Optional directory to write the audit report text file. Defaults to console only.

.EXAMPLE
    .\scripts\verify-worldbox-apis.ps1 -GameDir "C:\Program Files (x86)\Steam\steamapps\common\worldbox"
#>
[CmdletBinding()]
param(
    [string]$GameDir = $env:WORLDBOX_DIR,
    [string]$OutDir = ""
)

$ErrorActionPreference = "Stop"

# 1. Locate ilspycmd
$ilspyCmd = Get-Command ilspycmd -ErrorAction SilentlyContinue
$ilspy = if ($ilspyCmd) { $ilspyCmd.Source } else { $null }
if (-not $ilspy) {
    $fallbackIlspy = Join-Path $env:USERPROFILE ".dotnet\tools\ilspycmd.exe"
    if (Test-Path $fallbackIlspy) {
        $ilspy = $fallbackIlspy
    } else {
        Write-Error "ilspycmd not found. Install it with: dotnet tool install -g ilspycmd"
        exit 1
    }
}

# 2. Locate WorldBox directory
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
    Write-Error "Could not locate WorldBox installation. Set WORLDBOX_DIR or pass -GameDir."
    exit 1
}

$assemblyCSharp = Join-Path $GameDir "worldbox_Data\Managed\Assembly-CSharp.dll"
$nmlDll = Join-Path $GameDir "worldbox_Data\StreamingAssets\mods\NeoModLoader.dll"
$nmlPublicized = Join-Path $GameDir "worldbox_Data\StreamingAssets\mods\NML\Assembly-CSharp-Publicized.dll"

if (-not (Test-Path $assemblyCSharp)) {
    Write-Error "Assembly-CSharp.dll not found at: $assemblyCSharp"
    exit 1
}

$report = New-Object System.Collections.Generic.List[string]
function Add-Line([string]$line) {
    $report.Add($line)
    Write-Host $line
}

Add-Line "=== WorldBox API Audit Report ==="
Add-Line "Timestamp : $(Get-Date -Format 'o')"
Add-Line "GameDir   : $GameDir"
Add-Line "Assembly  : $assemblyCSharp"
Add-Line "NML DLL   : $(if (Test-Path $nmlDll) { $nmlDll } else { 'NOT FOUND' })"
Add-Line "Publicized: $(if (Test-Path $nmlPublicized) { $nmlPublicized } else { 'NOT FOUND (launch WorldBox once with NML enabled)' })"
Add-Line ""

function Inspect-Type([string]$title, [string]$typeName, [string]$pattern, [string]$dll = $assemblyCSharp) {
    Add-Line "------------------------------------------------------------"
    Add-Line "[$title] Type: $typeName"
    Add-Line "------------------------------------------------------------"
    try {
        $prevEap = $ErrorActionPreference
        $ErrorActionPreference = "Continue"
        try {
            $src = & $ilspy -t $typeName $dll 2>&1
            $exitCode = $LASTEXITCODE
        } finally {
            $ErrorActionPreference = $prevEap
        }
        if ($exitCode -ne 0) {
            Add-Line "WARNING: Failed to decompile $typeName ($exitCode)"
            return
        }
        $matches = $src | Select-String -Pattern $pattern -Context 0, 2
        if ($matches) {
            foreach ($m in $matches | Select-Object -First 80) {
                Add-Line $m.ToString().TrimEnd()
            }
        } else {
            Add-Line "(No lines matched pattern: $pattern)"
        }
    } catch {
        Add-Line "ERROR inspecting ${typeName}: $_"
    }
    Add-Line ""
}

# 3. SaveManager & SavedMap (saveVersion 16, loadMapFromBytes, RLE, frozen_tiles, worldLaws)
Inspect-Type "SaveManager" "SaveManager" "loadMapFromBytes|currentWorldToSavedMap|loadData|getMapFromPath"
Inspect-Type "SavedMap" "SavedMap" "saveVersion|width|height|tileMap|tileArray|tileAmounts|frozen_tiles|worldLaws|mapStats|toZip|create"

# 4. TileLibrary & TopTileLibrary (verify mapple spelling, snow variants, ice, summit, permafrost, rocklands, birch, desert)
Inspect-Type "TileLibrary" "TileLibrary" "deep_ocean|close_ocean|shallow_waters|sand|soil_low|soil_high|hills|mountains|summit"
Inspect-Type "TopTileLibrary" "TopTileLibrary" "mapple|maple|grass_|jungle_|savanna_|desert_|rocklands_|birch_|swamp_|permafrost_|infernal_|crystal_|flower_|clover_|snow_hills|snow_summit|snow_sand|ice"

# 5. BiomeAsset & BiomeLibrary (tree/bush/plant pools & biome IDs)
Inspect-Type "BiomeAsset" "BiomeAsset" "pot_trees_spawn|pot_plants_spawn|pot_saplings|pot_amount|grow_strength|addTree|addPlant|addSapling|addUnit|tile_low|tile_high"
Inspect-Type "BiomeLibrary" "BiomeLibrary" "id =|biome_grass|biome_jungle|biome_savanna|biome_desert|biome_birch|biome_maple|biome_swamp|biome_permafrost|biome_rocklands|biome_infernal|biome_crystal|biome_flower|biome_clover"

# 6. BuildingLibrary & BuildingManager (mineral deposits & addBuilding)
Inspect-Type "BuildingLibrary" "BuildingLibrary" "mineral_stone|mineral_metals|mineral_gold|mineral_silver|mineral_gems|mineral_adamantine|mineral_mythril|type_mineral|id ="
Inspect-Type "BuildingManager" "BuildingManager" "public Building addBuilding\("

# 7. Unit spawning & ActorAssetLibrary (wildlife)
Inspect-Type "ActorManager" "ActorManager" "public Actor spawnNewUnit\(|createNewUnit\("
Inspect-Type "ActorAssetLibrary" "ActorAssetLibrary" "id = ""(sheep|wolf|rabbit|fox|bear|crab|turtle|frog|hyena|rhino|buffalo|monkey|snake|scorpion|penguin|seal|cat)"""

# 8. WorldLaws (biome overgrowth, erosion, forever cold, etc.)
Inspect-Type "WorldLaws" "WorldLaws" "biome_overgrowth|erosion|forever_cold|grow_minerals|spread_trees|spread_plants|animals_spawn|world_law_"
Inspect-Type "WorldLawLibrary" "WorldLawLibrary" "biome_overgrowth|erosion|forever_cold|grow_minerals|spread_trees|spread_plants|animals_spawn"

# 9. NeoModLoader quick check
if (Test-Path $nmlDll) {
    Inspect-Type "NML BasicMod" "NeoModLoader.api.BasicMod``1" "OnModLoad|GetLocaleFilesDirectory|ModDeclare" $nmlDll
    Inspect-Type "NML AbstractWideWindow" "NeoModLoader.api.AbstractWideWindow``1" "CreateAndInit|SetSize" $nmlDll
}

if ($OutDir) {
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    $outPath = Join-Path $OutDir "worldbox-api-audit.txt"
    $report | Set-Content -Path $outPath -Encoding UTF8
    Write-Host "`nSaved report to: $outPath"
}

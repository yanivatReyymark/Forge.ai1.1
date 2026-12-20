# Copies Forge.ai into a new, clean project: Forge.ai1.1
#
# Only what the application actually needs. Environments, map data, unused
# models and regenerable output are left behind - see Docs/NOT_IN_GIT.md.
#
#   powershell -ExecutionPolicy Bypass -File Docs\new_clean_project.ps1
#
# Optional content (off by default):
#   -IncludeEntities     NPC prefabs and their models  (~660 MB)
#   -IncludePlaceholder  Simulation.unity, the old placeholder scene. Needs
#                        -IncludeEntities and the Modular Houses asset.
#   -IncludeMockups      UI mockups and reference captures (~160 MB)
#   -DryRun              List what would be copied, copy nothing.

[CmdletBinding()]
param(
    [string] $Source,
    [string] $Destination,
    [switch] $IncludeEntities,
    [switch] $IncludePlaceholder,
    [switch] $IncludeMockups,
    [switch] $DryRun
)

$ErrorActionPreference = 'Stop'

# Resolved here, not in the param block: $PSScriptRoot is not reliably populated
# while parameter defaults are being evaluated, and an empty one makes Split-Path
# throw before the script has said anything useful.
$scriptDir = $PSScriptRoot
if (-not $scriptDir -and $MyInvocation.MyCommand.Path) {
    $scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
}

if (-not $Source) {
    if (Test-Path (Join-Path (Get-Location).Path 'ProjectSettings')) {
        $Source = (Get-Location).Path                 # run from the project root
    } elseif ($scriptDir) {
        $Source = Split-Path -Parent $scriptDir       # run as Docs\new_clean_project.ps1
    } else {
        throw 'Cannot work out the project root. Pass -Source "C:\path\to\Forge.ai".'
    }
}
$Source = [System.IO.Path]::GetFullPath($Source)

if (-not $Destination) {
    $Destination = Join-Path (Split-Path -Parent $Source) 'Forge.ai1.1'
}
$Destination = [System.IO.Path]::GetFullPath($Destination)

if (-not (Test-Path (Join-Path $Source 'ProjectSettings'))) {
    throw "No ProjectSettings in '$Source' - that is not a Unity project root."
}
if ((Test-Path $Destination) -and (Get-ChildItem $Destination -Force | Select-Object -First 1)) {
    throw "Destination '$Destination' exists and is not empty. Move it aside first."
}
if ($IncludePlaceholder -and -not $IncludeEntities) {
    throw "-IncludePlaceholder needs -IncludeEntities: Simulation.unity instantiates the NPC prefabs."
}

Write-Host "source      : $Source"
Write-Host "destination : $Destination"
if ($DryRun) { Write-Host 'DRY RUN - nothing will be written' -ForegroundColor Yellow }
Write-Host ''

$copied = New-Object System.Collections.Generic.List[string]
$script:TotalMB = 0

function Copy-Tree {
    param([string] $Relative, [string] $Why, [string[]] $ExcludeDirs, [string[]] $ExcludeFiles)

    $from = Join-Path $Source $Relative
    if (-not (Test-Path $from)) { Write-Host ("  skip   {0,-46} (not present)" -f $Relative); return }

    $files = Get-ChildItem $from -Recurse -File -ErrorAction SilentlyContinue
    foreach ($x in $ExcludeDirs)  { $files = $files | Where-Object { $_.FullName -notlike "*\$x\*" } }
    foreach ($x in $ExcludeFiles) { $files = $files | Where-Object { $_.Name -ne $x } }
    $mb = [int](($files | Measure-Object Length -Sum).Sum / 1MB)
    $script:TotalMB += $mb
    Write-Host ("  copy   {0,-46} {1,6} MB   {2}" -f $Relative, $mb, $Why)
    $copied.Add($Relative)
    if ($DryRun) { return }

    $to = Join-Path $Destination $Relative
    New-Item -ItemType Directory -Force -Path $to | Out-Null
    # /E all subdirs, /NFL /NDL /NJH /NJS quiet, /R:1 /W:1 do not hang on a locked file
    $rc = @('/E','/NFL','/NDL','/NJH','/NJS','/NP','/R:1','/W:1')
    if ($ExcludeDirs)  { $rc += '/XD'; $rc += $ExcludeDirs }
    if ($ExcludeFiles) { $rc += '/XF'; $rc += $ExcludeFiles }
    robocopy $from $to @rc | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed on $Relative (exit $LASTEXITCODE)" }

    # A folder's own .meta lives in its parent. Without it Unity regenerates the
    # folder with a new GUID, and anything referencing the folder breaks.
    $meta = "$from.meta"
    if (Test-Path $meta) { Copy-Item $meta (Join-Path $Destination "$Relative.meta") -Force }
}

function Copy-Files {
    param([string[]] $Names, [string] $Why)
    foreach ($n in $Names) {
        $from = Join-Path $Source $n
        if (-not (Test-Path $from)) { continue }
        Write-Host ("  copy   {0,-46} {1,6}      {2}" -f $n, '', $Why)
        if ($DryRun) { continue }
        Copy-Item $from (Join-Path $Destination $n) -Force
    }
}

# --- the project itself -----------------------------------------------------
Write-Host 'Core' -ForegroundColor Cyan
Copy-Tree 'ProjectSettings'  'layers, physics, input, product identity'
Copy-Tree 'Packages'         'embedded URP carries the LiDAR patch; MicroSplat is licensed'

Write-Host ''
Write-Host 'Application' -ForegroundColor Cyan
foreach ($d in 'Scripts','Editor','Prefabs','Settings','Shaders','UI','Textures') {
    Copy-Tree "Assets\_Project\$d" ''
}
# One unreferenced 3.4 MB art source lives in here.
Copy-Tree 'Assets\_Project\Materials' '' -ExcludeFiles 'pea-gravel_metallic.psd','pea-gravel_metallic.psd.meta'
Copy-Tree 'Assets\Ezereal Assets'      'vehicle physics'
Copy-Tree 'Assets\Reyymark'            'LiDAR sensor asset'
Copy-Tree 'Assets\TextMesh Pro'        'all UI text'
Copy-Tree 'Assets\MicrosplatFeatures'  ''
Copy-Tree 'Assets\Settings'            ''
Copy-Tree 'Assets\HDRPDefaultResources' ''
# Required to COMPILE, not optional: INSSensor, OdometerSensor, WheelOdomPublisher,
# Ros2Config and SensorTransmitor all declare `using ROS2;`. Ros2Config.Enabled
# only stops the node being created at runtime - the assembly must still be there.
Copy-Tree 'Assets\Ros2ForUnity'       'compile-time dependency of the sensor scripts'

Write-Host ''
Write-Host 'Vehicles' -ForegroundColor Cyan
# The PSD File folder holds a 58.6 MB artist source that nothing references,
# and it is the only file in the whole project over GitHub's 50 MiB warning.
Copy-Tree 'Assets\RTS_24' 'the default PlayerPrefab' -ExcludeDirs 'PSD File'
Copy-Tree 'Assets\_Project\Models\JLTV'          'second vehicle in the dropdown'
Copy-Tree 'Assets\_Project\Models\Truck_LowPoly' 'Electric Truck'

# --- optional ---------------------------------------------------------------
if ($IncludeEntities) {
    Write-Host ''
    Write-Host 'Entities (optional)' -ForegroundColor Cyan
    Copy-Tree 'Assets\_Project\Models\Drones'  'Drone.prefab'
    Copy-Tree 'Assets\_Project\Models\Humans'  'Human.prefab'
    Copy-Tree 'Assets\Abrams'                  'AbramsM1.prefab'
    Copy-Tree 'Assets\LowPoly_M2'              'Bradley_M2.prefab'
    Copy-Tree 'Assets\LowPolySoldiers_demo'    'Soldier.prefab'
    Copy-Tree 'Assets\LowPolySoldierDemo'      ''
}
if ($IncludePlaceholder) {
    Write-Host ''
    Write-Host 'Placeholder scene (optional)' -ForegroundColor Cyan
    Copy-Tree 'Assets\_Project\Scenes' 'needs the Modular Houses asset from the Asset Store'
}
if ($IncludeMockups) { Write-Host ''; Copy-Tree 'Forge-ai-mockup' 'UI designs'; Copy-Tree 'SensorShots' 'reference captures' }

# --- root files -------------------------------------------------------------
Write-Host ''
Write-Host 'Root' -ForegroundColor Cyan
Copy-Tree  'Docs' 'operator guide, inventories, plans'
Copy-Files @('.gitignore','.gitattributes','.vsconfig','CLAUDE.md','README.md','HANDOFF.md',
             'Forge.ai Simulation Framework.png') 'documentation and config'

# --- fill in folder .meta files ---------------------------------------------
# A folder's .meta lives in its parent, so copying Assets\_Project\Models\JLTV
# never brings Models.meta, _Project.meta or Assets.meta. Unity would regenerate
# those with fresh GUIDs. Harmless for most folders, not worth the risk.
if (-not $DryRun) {
    $filled = 0
    Get-ChildItem $Destination -Recurse -Directory | ForEach-Object {
        $rel  = $_.FullName.Substring($Destination.Length).TrimStart('\')
        $dest = Join-Path $Destination "$rel.meta"
        $src  = Join-Path $Source      "$rel.meta"
        if ((-not (Test-Path $dest)) -and (Test-Path $src)) {
            Copy-Item $src $dest -Force; $filled++
        }
    }
    foreach ($top in 'Assets','Packages') {
        $dest = Join-Path $Destination "$top.meta"
        $src  = Join-Path $Source      "$top.meta"
        if ((-not (Test-Path $dest)) -and (Test-Path $src)) { Copy-Item $src $dest -Force; $filled++ }
    }
    if ($filled) { Write-Host ''; Write-Host "  filled in $filled folder .meta files" -ForegroundColor Green }
}

# --- prune prefabs whose models were not copied ------------------------------
if (-not $IncludeEntities -and -not $DryRun) {
    $entities = Join-Path $Destination 'Assets\_Project\Prefabs\Entities'
    if (Test-Path $entities) {
        Remove-Item $entities -Recurse -Force
        Remove-Item "$entities.meta" -Force -ErrorAction SilentlyContinue
        Write-Host ''
        Write-Host '  removed Prefabs\Entities - its models were not copied, so every' -ForegroundColor Yellow
        Write-Host '  prefab in it would have opened with missing references.' -ForegroundColor Yellow
    }
}

# --- result ------------------------------------------------------------------
Write-Host ''
Write-Host '--- result -----------------------------------------------------' -ForegroundColor Cyan
Write-Host ("  {0} trees, about {1} MB" -f $copied.Count, $script:TotalMB)
if ($DryRun) { Write-Host '  (dry run - nothing was written)' -ForegroundColor Yellow; return }

Write-Host ''
Write-Host 'Next:' -ForegroundColor Cyan
Write-Host '  1. Open Forge.ai1.1 in Unity 6000.3.16f1 - the same version, exactly.'
Write-Host '     The first import takes a while; Library/ is rebuilt from scratch.'
Write-Host '  2. There is no environment yet. Restore one from the separate storage'
Write-Host '     (Isfiya needs Assets/SRP as well - see Docs/NOT_IN_GIT.md), or open'
Write-Host '     the placeholder scene if you copied it.'
Write-Host '  3. Check the console on first open. Missing-script or missing-prefab'
Write-Host '     errors mean something in the table was needed after all.'
Write-Host ''
Write-Host '  productName and companyName were copied unchanged, on purpose: together'
Write-Host '  they form the PlayerPrefs path, and changing them hands the new project'
Write-Host '  an empty settings folder. The version lives on the folder, as it does'
Write-Host '  for build folders.'

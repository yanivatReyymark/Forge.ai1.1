# Builds a self-contained user package: Forge + ArduPilot SITL + QGroundControl + VeloView + the
# Foxglove bridge (+ Mission Planner on request), with the Rover tuning, a sample mission, the
# guides and launchers. The Foxglove app itself is not included: it is not ours to redistribute,
# the user downloads it from https://foxglove.dev/download.
#
# Layout produced:
#   Forge.ai_Package_v<version>\
#     Start Forge.bat, Start Foxglove Bridge.bat, Start VeloView.bat
#     Forge.ai_User_Guide_he.pdf    the guide the USER GUIDE button / F1 in Forge opens
#     Forge.ai_Installation_Guide_he.docx   the same guide, editable
#     Forge\            the Forge build (exe, data, config.json, forge_rover.param)
#     SITL\             ArduRover.exe + its DLLs + default_params\
#     QGC\              QGroundControl (bin\QGroundControl.exe)
#     VeloView\         VeloView, for the LiDAR stream (UDP 2368)
#     FoxgloveBridge\   ROS 2 -> Foxglove, standalone (built by make_foxglove_bridge.py)
#     MissionPlanner\   only with -IncludeMissionPlanner
#     Docs\             operator guide, sample mission, Foxglove layout, VeloView calibration,
#                       offline Isfiya map for QGC (built by make_qgc_map.py),
#                       README.txt, NOTICE.txt (licences and sources)
#
# Forge finds SITL\, QGC\ and MissionPlanner\ beside its own folder by itself (SitlConfig), so the
# package works wherever it is unpacked - no paths to edit.
#
# Usage (PowerShell):
#   & "C:\Projects\Unity Projects\Forge.ai1.1\Docs\pack_release.ps1" -MeasureOnly     # sizes only, copies nothing
#   & "C:\Projects\Unity Projects\Forge.ai1.1\Docs\pack_release.ps1"                  # build the folder
#   & "C:\Projects\Unity Projects\Forge.ai1.1\Docs\pack_release.ps1" -Zip             # ... and zip it
#   ... -Replace      # delete the previous package folder and zip of this version first
# Options: -ForgeBuild <folder>  -SitlFolder <folder>  -QgcFolder <folder>  -VeloViewFolder <folder>
#          -BridgeFolder <folder>  -IncludeMissionPlanner  -MissionPlannerFolder <folder>  -OutDir <folder>

param(
    [string]$ForgeBuild,
    [string]$SitlFolder = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Mission Planner\sitl'),
    [string]$QgcFolder = 'C:\Program Files\QGroundControl',
    [string]$VeloViewFolder,
    [string]$BridgeFolder,
    [switch]$IncludeMissionPlanner,
    [string]$MissionPlannerFolder = 'C:\Program Files (x86)\Mission Planner',
    [string]$OutDir,
    [switch]$MeasureOnly,
    [switch]$Zip,
    [switch]$Replace
)

$ErrorActionPreference = 'Stop'
$here = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
$project = Split-Path -Parent $here

# ---- locate the parts ------------------------------------------------------------------------
if (-not $ForgeBuild) {
    $ForgeBuild = Get-ChildItem (Join-Path $project 'Build') -Directory -Filter 'Forge.ai_v*' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $ForgeBuild -or -not (Test-Path (Join-Path $ForgeBuild 'Forge.ai.exe'))) {
    throw "No Forge build found. Build it first (Tools > Build > Build Windows (versioned folder)) or pass -ForgeBuild."
}
$version = (Split-Path -Leaf $ForgeBuild) -replace '^Forge\.ai_v', ''

if (-not $VeloViewFolder) {
    $VeloViewFolder = Get-ChildItem 'C:\Program Files' -Directory -Filter 'VeloView*' -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
}

if (-not $BridgeFolder) { $BridgeFolder = Join-Path $project 'Build\FoxgloveBridge' }

$parts = [ordered]@{
    'Forge'          = $ForgeBuild
    'SITL'           = $SitlFolder
    'QGC'            = $QgcFolder
    'VeloView'       = $VeloViewFolder
    'FoxgloveBridge' = $BridgeFolder
}
if ($IncludeMissionPlanner) { $parts['MissionPlanner'] = $MissionPlannerFolder }

$missing = @()
if (-not (Test-Path (Join-Path $SitlFolder 'ArduRover.exe'))) { $missing += "SITL: no ArduRover.exe in $SitlFolder (start Rover once from Mission Planner's Simulation tab, or pass -SitlFolder)" }
if (-not (Test-Path (Join-Path $QgcFolder 'bin\QGroundControl.exe'))) { $missing += "QGC: no bin\QGroundControl.exe in $QgcFolder (pass -QgcFolder)" }
if (-not $VeloViewFolder -or -not (Test-Path (Join-Path $VeloViewFolder 'bin\VeloView.exe'))) { $missing += "VeloView: not found under C:\Program Files (pass -VeloViewFolder)" }
if (-not (Test-Path (Join-Path $BridgeFolder 'bin\foxglove_bridge.exe'))) { $missing += "FoxgloveBridge: no bin\foxglove_bridge.exe in $BridgeFolder (run Docs\make_foxglove_bridge.py, or pass -BridgeFolder)" }
foreach ($doc in 'isfiya_street.waypoints', 'forge_foxglove_layout.json', 'Forge_LiDAR_VeloView.xml', 'forge_veloview.py', 'Forge.ai_Installation_Guide_he.docx', 'Forge.ai_User_Guide_he.pdf', 'package_foxglove_bridge.bat') {
    if (-not (Test-Path (Join-Path $here $doc))) { $missing += "Docs: no $doc in $here" }
}
$qgcMap = Join-Path $project 'Build\QgcMap\isfiya.qgctiledb'
if (-not (Test-Path $qgcMap)) { $missing += "QGC map: no $qgcMap (run Docs\make_qgc_map.py with isfaia_ortho.png)" }
if ($IncludeMissionPlanner -and -not (Test-Path (Join-Path $MissionPlannerFolder 'MissionPlanner.exe'))) { $missing += "Mission Planner: not found in $MissionPlannerFolder" }

# ---- what is copied from each part -----------------------------------------------------------
# SITL: only the Rover binary, the DLLs it needs and the stock defaults - not json\ (a previous
# run's eeprom and logs) and not the other vehicles' binaries.
function Get-PartFiles($name, $src) {
    if (-not $src -or -not (Test-Path $src)) { return @() }
    switch ($name) {
        'SITL' {
            $f = @(Get-Item (Join-Path $src 'ArduRover.exe') -ErrorAction SilentlyContinue)
            $f += Get-ChildItem $src -File -Filter '*.dll'
            $dp = Join-Path $src 'default_params'
            if (Test-Path $dp) { $f += Get-ChildItem $dp -File -Recurse }
            return $f
        }
        'Forge' {
            # Burst debug info is not for shipping; SensorsOutput is a previous run's recordings.
            return Get-ChildItem $src -File -Recurse | Where-Object {
                $_.FullName -notmatch '_BurstDebugInformation_DoNotShip' -and $_.FullName -notmatch '\\SensorsOutput\\' -and $_.FullName -notmatch '\\Forge\.ai_v[^\\]*\\Logs\\'
            }
        }
        default { return Get-ChildItem $src -File -Recurse }
    }
}

$sizes = [ordered]@{}
$files = @{}
foreach ($name in $parts.Keys) {
    $f = @(Get-PartFiles $name $parts[$name])
    $files[$name] = $f
    $sizes[$name] = ($f | Measure-Object Length -Sum).Sum
}

Write-Host ""
Write-Host "Forge.ai package v$version"
foreach ($name in $parts.Keys) {
    $mb = [math]::Round(($sizes[$name] / 1MB), 0)
    $src = if ($parts[$name]) { $parts[$name] } else { '(not found)' }
    '{0,-15} {1,8:N0} MB   {2}' -f $name, $mb, $src | Write-Host
}
$total = ($sizes.Values | Measure-Object -Sum).Sum
'{0,-15} {1,8:N0} MB' -f 'TOTAL', ($total / 1MB) | Write-Host
foreach ($m in $missing) { Write-Host "MISSING  $m" -ForegroundColor Yellow }

if ($MeasureOnly) { return }
if ($missing.Count -gt 0) { throw "Some parts are missing (above). Fix them or pass their folders, then run again." }

# ---- copy ------------------------------------------------------------------------------------
if (-not $OutDir) { $OutDir = Join-Path (Split-Path -Parent $project) "Forge.ai_Package_v$version" }
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir).TrimEnd('\')
$zipPath = "$OutDir.zip"
if ($Replace) {
    # Only ever delete a folder this script made.
    if (Test-Path $OutDir) {
        if (-not (Test-Path (Join-Path $OutDir 'Start Forge.bat'))) { throw "$OutDir does not look like a Forge package - not deleting it." }
        Write-Host "Deleting the previous package $OutDir ..."
        Remove-Item -LiteralPath $OutDir -Recurse -Force
    }
    if ($Zip -and (Test-Path $zipPath)) { Remove-Item -LiteralPath $zipPath -Force }
}
if (Test-Path $OutDir) { throw "$OutDir already exists - add -Replace to delete it first, or pass another -OutDir." }
if ($Zip -and (Test-Path $zipPath)) { throw "$zipPath already exists - add -Replace to delete it first." }
New-Item -ItemType Directory -Path $OutDir | Out-Null

foreach ($name in $parts.Keys) {
    Write-Host "Copying $name ..."
    $src = (Resolve-Path $parts[$name]).Path.TrimEnd('\')
    foreach ($f in $files[$name]) {
        $rel = $f.FullName.Substring($src.Length).TrimStart('\')
        $dst = Join-Path (Join-Path $OutDir $name) $rel
        $dir = Split-Path -Parent $dst
        if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        Copy-Item -LiteralPath $f.FullName -Destination $dst
    }
}

# Docs: sample mission and notes.
$docs = Join-Path $OutDir 'Docs'
New-Item -ItemType Directory -Path $docs | Out-Null
# The street route only: forge_field_loop.waypoints is an old test loop in the field.
Copy-Item (Join-Path $here 'isfiya_street.waypoints') -Destination $docs
Copy-Item (Join-Path $here 'forge_foxglove_layout.json') -Destination $docs
Copy-Item (Join-Path $here 'Forge_LiDAR_VeloView.xml') -Destination $docs
Copy-Item (Join-Path $here 'forge_veloview.py') -Destination $docs
Copy-Item $qgcMap -Destination $docs
Get-ChildItem $here -File -Filter 'Forge.ai_Operator_Guide*.docx' | Copy-Item -Destination $docs
Copy-Item (Join-Path $here 'Forge.ai_Installation_Guide_he.docx') -Destination $OutDir
# UserGuideButton looks here first, so the package always opens this copy.
Copy-Item (Join-Path $here 'Forge.ai_User_Guide_he.pdf') -Destination $OutDir
# One launcher in the root and the same file inside FoxgloveBridge\: it finds its folder from either.
Copy-Item (Join-Path $here 'package_foxglove_bridge.bat') -Destination (Join-Path $OutDir 'Start Foxglove Bridge.bat')

@"
@echo off
rem Starts Forge.ai. Pick the map and the ARDUPILOT mode in the lobby, then Launch.
start "" "%~dp0Forge\Forge.ai.exe"
"@ | Set-Content -Path (Join-Path $OutDir 'Start Forge.bat') -Encoding ASCII

@"
@echo off
rem LiDAR viewer, opened on Forge's live stream with Forge's calibration. Same as the VELOVIEW button.
set "FORGE_VELOVIEW_CALIBRATION=%~dp0Docs\Forge_LiDAR_VeloView.xml"
start "" "%~dp0VeloView\bin\VeloView.exe" "--script=%~dp0Docs\forge_veloview.py"
"@ | Set-Content -Path (Join-Path $OutDir 'Start VeloView.bat') -Encoding ASCII

@"
Forge.ai v$version - user package
===============================

Requirements: Windows 10/11 64-bit, a DirectX 12 GPU (NVIDIA RTX recommended), ~$([math]::Ceiling($total / 1GB) + 2) GB free disk.

Full instructions (Hebrew): Forge.ai_User_Guide_he.pdf in the package folder, or the USER GUIDE
button / F1 inside Forge.

Start:   double-click "Start Forge.bat".
Lobby:   choose the map, the vehicle and the ARDUPILOT mode (OFF / MISSION PLANNER / QGC / MP + QGC /
         MANUAL SITL), then Launch. Forge starts SITL and the ground station itself, from the
         SITL\ and QGC\ folders in this package.

Keys while driving:
  WASD      drive (when you have the vehicle)
  F6        switch the driver: ArduPilot <-> you. With ArduPilot OFF in the lobby, F6 starts it.
  F7        allow / inhibit ArduPilot driving
  F8        ROS 2 panel
  F1        open the user guide
  T         teleport (click in the view)

Running a mission in QGroundControl:
  Plan > Open > Docs\isfiya_street.waypoints > Upload, wait for "Ready To Fly", Arm, Start Mission.
  Press F7 in Forge to let ArduPilot drive. Upload is needed once - the mission is kept in SITL\.
  Without an uploaded mission, Auto is refused ("MAV_CMD_DO_SET_MODE command failed").
  To run it again: Hold, then Mission.

Aerial map of Isfiya in QGroundControl (once, works offline):
  Q icon > Application Settings > Maps:
  1. Import Map Tiles > Import > Append to existing sets > Docs\isfiya.qgctiledb
  2. Custom Map URL > Server URL:  http://127.0.0.1:18764/{z}/{x}/{y}.png
     (nothing listens there; QGC only shows this layer when the field is not empty)
  3. Provider: CustomURL, Type: Custom
  If an earlier version of this map was imported before, choose Replace existing sets in step 1.

LiDAR in VeloView:
  Forge sends Velodyne VLS-128 packets to UDP 2368 on this computer.
  Press VELOVIEW in Forge (or run "Start VeloView.bat"): it opens on the live stream with Forge's
  calibration. By hand: File > Open > Sensor Stream, add Docs\Forge_LiDAR_VeloView.xml to the
  calibration list and select it. The simulated unit covers 120 degrees ahead and -20..+20 degrees
  vertically; any other calibration shows wrong heights and distances.

ROS 2 sensors in Foxglove:
  1. Install Foxglove once from https://foxglove.dev/download (free account, internet needed).
  2. Lobby: ROS 2 OUTPUT must be ON (it is by default). Launch.
  3. Press FOXGLOVE in Forge: it starts the bridge and opens Foxglove connected to it.
  4. By hand instead: run "Start Foxglove Bridge.bat", leave its window open, and in Foxglove
     Open connection > Foxglove WebSocket > ws://localhost:8765
  5. Once: Layouts > Import from file > Docs\forge_foxglove_layout.json
  Topics: /imu/data  /lidar/points  /gps/fix  /tf
  A schema error on /wheel_odom is expected (Forge's own message type); only that topic is skipped.

Settings: Forge\config.json (physics rate, ArduPilot rates). Rover tuning: Forge\forge_rover.param.
Recordings are written to Forge\SensorsOutput\.
"@ | Set-Content -Path (Join-Path $docs 'README.txt') -Encoding ASCII

@"
Third-party software in this package
====================================

ArduPilot (SITL\ArduRover.exe)       GPL v3       source: https://github.com/ArduPilot/ardupilot
QGroundControl (QGC\)                Apache 2.0 / GPL v3 (dual)   source: https://github.com/mavlink/qgroundcontrol
VeloView (VeloView\)                 Apache 2.0   source: https://gitlab.kitware.com/LidarView/VeloView-Velodyne
Mission Planner (MissionPlanner\, if present)   GPL v3   source: https://github.com/ArduPilot/MissionPlanner
Foxglove bridge (FoxgloveBridge\)    MIT          source: https://github.com/foxglove/foxglove-sdk
ROS 2 Humble, Fast DDS (FoxgloveBridge\, Forge\)   Apache 2.0   source: https://github.com/ros2
                                     every package and licence: FoxgloveBridge\LICENSES.txt
Isfiya map and aerial image (Forge\, Docs\isfiya.qgctiledb)   source data: Realscape
Cygwin runtime (SITL\*.dll)          LGPL v3      source: https://cygwin.com

Each program's own licence files are in its folder. The GPL components are redistributed
unmodified; their complete source code is available at the addresses above.
"@ | Set-Content -Path (Join-Path $docs 'NOTICE.txt') -Encoding ASCII

$final = (Get-ChildItem $OutDir -File -Recurse | Measure-Object Length -Sum).Sum
Write-Host ("Package folder: {0}  ({1:N0} MB)" -f $OutDir, ($final / 1MB))

# ---- zip -------------------------------------------------------------------------------------
# Compress-Archive cannot take files over 2 GB (Windows PowerShell 5.1), and the map's data file
# is larger than that - so 7-Zip if it is installed, else Windows' own tar.
if ($Zip) {
    $sevenZip = @('C:\Program Files\7-Zip\7z.exe', 'C:\Program Files (x86)\7-Zip\7z.exe') | Where-Object { Test-Path $_ } | Select-Object -First 1
    Write-Host "Zipping to $zipPath ..."
    if ($sevenZip) { & $sevenZip a -tzip -mx=5 $zipPath "$OutDir\*" | Out-Null }
    else { & tar.exe -a -c -f $zipPath -C $OutDir . }
    if (Test-Path $zipPath) { Write-Host ("Zip: {0}  ({1:N0} MB)" -f $zipPath, ((Get-Item $zipPath).Length / 1MB)) }
    else { Write-Host "Zip failed." -ForegroundColor Red }
}

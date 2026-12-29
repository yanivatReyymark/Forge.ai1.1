# Builds a self-contained user package: Forge + ArduPilot SITL + QGroundControl + VeloView
# (+ Mission Planner on request), with the Rover tuning, a sample mission and a launcher.
#
# Layout produced:
#   Forge.ai_Package_v<version>\
#     Start Forge.bat
#     Forge\            the Forge build (exe, data, config.json, forge_rover.param)
#     SITL\             ArduRover.exe + its DLLs + default_params\
#     QGC\              QGroundControl (bin\QGroundControl.exe)
#     VeloView\         VeloView, for the LiDAR stream (HDL-32, UDP 2368)
#     MissionPlanner\   only with -IncludeMissionPlanner
#     Docs\             sample mission, README.txt, NOTICE.txt (licences and sources)
#
# Forge finds SITL\, QGC\ and MissionPlanner\ beside its own folder by itself (SitlConfig), so the
# package works wherever it is unpacked - no paths to edit.
#
# Usage (PowerShell):
#   & "C:\Projects\Unity Projects\Forge.ai1.1\Docs\pack_release.ps1" -MeasureOnly     # sizes only, copies nothing
#   & "C:\Projects\Unity Projects\Forge.ai1.1\Docs\pack_release.ps1"                  # build the folder
#   & "C:\Projects\Unity Projects\Forge.ai1.1\Docs\pack_release.ps1" -Zip             # ... and zip it
# Options: -ForgeBuild <folder>  -SitlFolder <folder>  -QgcFolder <folder>  -VeloViewFolder <folder>
#          -IncludeMissionPlanner  -MissionPlannerFolder <folder>  -OutDir <folder>

param(
    [string]$ForgeBuild,
    [string]$SitlFolder = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Mission Planner\sitl'),
    [string]$QgcFolder = 'C:\Program Files\QGroundControl',
    [string]$VeloViewFolder,
    [switch]$IncludeMissionPlanner,
    [string]$MissionPlannerFolder = 'C:\Program Files (x86)\Mission Planner',
    [string]$OutDir,
    [switch]$MeasureOnly,
    [switch]$Zip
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

$parts = [ordered]@{
    'Forge'    = $ForgeBuild
    'SITL'     = $SitlFolder
    'QGC'      = $QgcFolder
    'VeloView' = $VeloViewFolder
}
if ($IncludeMissionPlanner) { $parts['MissionPlanner'] = $MissionPlannerFolder }

$missing = @()
if (-not (Test-Path (Join-Path $SitlFolder 'ArduRover.exe'))) { $missing += "SITL: no ArduRover.exe in $SitlFolder (start Rover once from Mission Planner's Simulation tab, or pass -SitlFolder)" }
if (-not (Test-Path (Join-Path $QgcFolder 'bin\QGroundControl.exe'))) { $missing += "QGC: no bin\QGroundControl.exe in $QgcFolder (pass -QgcFolder)" }
if (-not $VeloViewFolder -or -not (Test-Path $VeloViewFolder)) { $missing += "VeloView: not found under C:\Program Files (pass -VeloViewFolder)" }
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
if (Test-Path $OutDir) { throw "$OutDir already exists - delete it or pass another -OutDir." }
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
Get-ChildItem $here -File -Filter 'Forge.ai_Operator_Guide*.docx' | Copy-Item -Destination $docs

@"
@echo off
rem Starts Forge.ai. Pick the map and the ARDUPILOT mode in the lobby, then Launch.
start "" "%~dp0Forge\Forge.ai.exe"
"@ | Set-Content -Path (Join-Path $OutDir 'Start Forge.bat') -Encoding ASCII

@"
Forge.ai v$version - user package
===============================

Requirements: Windows 10/11 64-bit, a DirectX 12 GPU (NVIDIA RTX recommended), ~$([math]::Ceiling($total / 1GB) + 2) GB free disk.

Start:   double-click "Start Forge.bat".
Lobby:   choose the map, the vehicle and the ARDUPILOT mode (OFF / MISSION PLANNER / QGC / MP + QGC /
         MANUAL SITL), then Launch. Forge starts SITL and the ground station itself, from the
         SITL\ and QGC\ folders in this package.

Keys while driving:
  WASD      drive (when you have the vehicle)
  F6        switch the driver: ArduPilot <-> you. With ArduPilot OFF in the lobby, F6 starts it.
  F7        allow / inhibit ArduPilot driving
  F8        ROS 2 panel
  T         teleport (click in the view)

Running a mission in QGroundControl:
  Plan > Open > Docs\isfiya_street.waypoints > Upload, wait for "Ready To Fly", Arm, Start Mission.
  Press F7 in Forge to let ArduPilot drive. Upload is needed once - the mission is kept in SITL\.
  Without an uploaded mission, Auto is refused ("MAV_CMD_DO_SET_MODE command failed").
  To run it again: Hold, then Mission.

LiDAR in VeloView:
  Forge sends Velodyne HDL-32 packets to UDP 2368 on this computer.
  Run VeloView.exe from the VeloView folder > File > Open > Sensor Stream > HDL-32.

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
    $zipPath = "$OutDir.zip"
    $sevenZip = @('C:\Program Files\7-Zip\7z.exe', 'C:\Program Files (x86)\7-Zip\7z.exe') | Where-Object { Test-Path $_ } | Select-Object -First 1
    Write-Host "Zipping to $zipPath ..."
    if ($sevenZip) { & $sevenZip a -tzip -mx=5 $zipPath "$OutDir\*" | Out-Null }
    else { & tar.exe -a -c -f $zipPath -C $OutDir . }
    if (Test-Path $zipPath) { Write-Host ("Zip: {0}  ({1:N0} MB)" -f $zipPath, ((Get-Item $zipPath).Length / 1MB)) }
    else { Write-Host "Zip failed." -ForegroundColor Red }
}

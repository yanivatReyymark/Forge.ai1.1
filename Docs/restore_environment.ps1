# Brings one environment back into Forge.ai1.1 from wherever the map data is kept.
#
#   powershell -ExecutionPolicy Bypass -File Docs\restore_environment.ps1 Isfaia
#   powershell -ExecutionPolicy Bypass -File Docs\restore_environment.ps1 Taiwan-1.14.0 -DryRun
#
# -From  where the map data lives. Defaults to the original project next door;
#        point it at the external drive or NAS once the backup exists.
#
# Environments are not in the repository: four files exceed GitHub's hard
# 100 MiB per-file limit. Docs/NOT_IN_GIT.md is the inventory.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Isfaia','Taiwan-1.14.0','GivatNili090826','GivatNili110926','GivatNili060826')]
    [string] $Environment,

    [string] $From,
    [string] $To,
    [switch] $IncludeLandcover,   # Assets/Resources, 650 MB of Realscape terrain-pipeline input
    [switch] $DryRun
)

$ErrorActionPreference = 'Stop'

$scriptDir = $PSScriptRoot
if (-not $scriptDir -and $MyInvocation.MyCommand.Path) {
    $scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
}
if (-not $To) {
    $To = if (Test-Path (Join-Path (Get-Location).Path 'ProjectSettings')) { (Get-Location).Path }
          else { Split-Path -Parent $scriptDir }
}
$To = [System.IO.Path]::GetFullPath($To)
if (-not $From) { $From = Join-Path (Split-Path -Parent $To) 'Forge.ai' }
$From = [System.IO.Path]::GetFullPath($From)

if (-not (Test-Path (Join-Path $To   'ProjectSettings'))) { throw "'$To' is not a Unity project." }
if (-not (Test-Path (Join-Path $From 'Assets')))          { throw "No Assets folder in '$From'." }

Write-Host "environment : $Environment"
Write-Host "from        : $From"
Write-Host "to          : $To"
if ($DryRun) { Write-Host 'DRY RUN - nothing will be written' -ForegroundColor Yellow }
Write-Host ''

# Every environment needs its scene, its extracted terrain, and the HDRP terrain
# sample - the scenes reference it and nothing else in the project does.
$paths = @(
    "Assets\Scenes\$Environment.unity",
    "Assets\Scenes\$Environment.unity.meta",
    "Assets\_Project\Extracted\$Environment",
    'Assets\SRP'
)

# The Givat Nili scenes additionally reference the Realscape map data and a set
# of props that no other environment uses.
if ($Environment -like 'GivatNili*') {
    $paths += 'Assets\Maps', 'Assets\GivatNiliTilesTextures',
              'Assets\Road', 'Assets\Road gate', 'Assets\antenna'
}
if ($Environment -eq 'GivatNili110926') { $paths += 'Assets\ThermalBoxes' }
if ($IncludeLandcover)                  { $paths += 'Assets\Resources' }

$totalMB = 0
foreach ($rel in $paths) {
    $src = Join-Path $From $rel
    if (-not (Test-Path $src)) { Write-Host ("  skip   {0,-46} (not in source)" -f $rel) -ForegroundColor Yellow; continue }

    $isDir = (Get-Item $src).PSIsContainer
    $mb = if ($isDir) {
              [int](((Get-ChildItem $src -Recurse -File -ErrorAction SilentlyContinue |
                      Measure-Object Length -Sum).Sum) / 1MB)
          } else { [int]((Get-Item $src).Length / 1MB) }
    $totalMB += $mb

    $dst = Join-Path $To $rel
    if (Test-Path $dst) { Write-Host ("  have   {0,-46} {1,6} MB (already here)" -f $rel, $mb); continue }
    Write-Host ("  copy   {0,-46} {1,6} MB" -f $rel, $mb)
    if ($DryRun) { continue }

    if ($isDir) {
        New-Item -ItemType Directory -Force -Path $dst | Out-Null
        robocopy $src $dst /E /NFL /NDL /NJH /NJS /NP /R:1 /W:1 | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "robocopy failed on $rel (exit $LASTEXITCODE)" }
        # A folder's .meta lives in its parent; without it Unity makes a new GUID.
        $meta = "$src.meta"
        if (Test-Path $meta) { Copy-Item $meta "$dst.meta" -Force }
    } else {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) | Out-Null
        Copy-Item $src $dst -Force
    }
}

Write-Host ''
Write-Host ("  about {0} MB" -f $totalMB) -ForegroundColor Cyan
if ($DryRun) { Write-Host '  (dry run - nothing was written)' -ForegroundColor Yellow; return }

Write-Host ''
Write-Host 'Next, in Unity:' -ForegroundColor Cyan
Write-Host "  1. Let the import finish, then open Assets/Scenes/$Environment.unity."
Write-Host '  2. File > Build Profiles > add the scene to the build list, or the'
Write-Host '     entry-screen dropdown cannot load it - EnvironmentCatalog walks'
Write-Host '     SceneUtility.GetScenePathByBuildIndex and skips what is not there.'
Write-Host '  3. Press Play, pick the environment, Launch, and drive.'
Write-Host ''
Write-Host '  Magenta surfaces are materials the Realscape package never carried,'
Write-Host '  not a shader fault. Tools > Scene > Missing Materials reports them.'

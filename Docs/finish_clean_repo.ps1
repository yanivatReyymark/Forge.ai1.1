# Finishes the clean Forge.ai repository.
#
# The first commit (project settings and documentation) is already in place.
# This script stages and commits the rest in chunks, so that each push stays
# well under GitHub's pack limit. It does not delete anything and it does not
# push - the remote is added by hand at the end.
#
# Run from the project root:
#   powershell -ExecutionPolicy Bypass -File Docs\finish_clean_repo.ps1

$ErrorActionPreference = 'Stop'

if (-not (Test-Path '.git'))            { throw 'Run this from the project root (no .git here).' }
if (-not (Test-Path 'ProjectSettings')) { throw 'Run this from the project root (no ProjectSettings here).' }

$head = git log --oneline -1 2>$null
if (-not $head) { throw 'The clean repository has no first commit yet.' }
Write-Host "Starting from: $head" -ForegroundColor Cyan
Write-Host ''

function Commit-Chunk {
    param([string]$Label, [string[]]$Paths, [string]$Message)

    $present = $Paths | Where-Object { Test-Path $_ }
    if (-not $present) { Write-Host "  $Label - nothing to add, skipped"; return }

    Write-Host "Staging $Label ..." -ForegroundColor Yellow
    $t0 = Get-Date
    git add -- @present
    if ($LASTEXITCODE -ne 0) { throw "git add failed for $Label" }

    $staged = (git diff --cached --name-only | Measure-Object -Line).Lines
    if ($staged -eq 0) { Write-Host "  nothing new, skipped"; return }

    git commit -q -m $Message
    if ($LASTEXITCODE -ne 0) { throw "git commit failed for $Label" }

    $secs = [int]((Get-Date) - $t0).TotalSeconds
    Write-Host ("  committed {0} files in {1}s" -f $staged, $secs) -ForegroundColor Green
    Write-Host ''
}

# --- 2/5  embedded packages -------------------------------------------------
# HDRP, MicroSplat and the embedded URP copy that carries the LiDAR patch.
Commit-Chunk 'Packages' @('Packages') @'
Embedded packages

HDRP, MicroSplat and the embedded URP copy. URP is embedded because the LiDAR
asset's pipeline patch lives inside it, which is why it cannot simply be
removed from the manifest.
'@

# --- 3/5  the application ---------------------------------------------------
Commit-Chunk 'application code' @(
    'Assets/_Project/Scripts', 'Assets/_Project/Editor', 'Assets/_Project/Prefabs',
    'Assets/_Project/Settings', 'Assets/_Project/Shaders', 'Assets/_Project/Materials',
    'Assets/_Project/UI', 'Assets/_Project/Textures', 'Assets/_Project/Scenes',
    'Assets/Reyymark', 'Assets/Ezereal Assets', 'Assets/Ros2ForUnity',
    'Assets/TextMesh Pro', 'Assets/MicrosplatFeatures', 'Assets/Settings',
    'Assets/HDRPDefaultResources'
) @'
Simulation application: scripts, editor tools, prefabs and settings

Sensor cameras and custom passes, the environment import tools, the entry
screen, the teleport overlay, the LiDAR asset and the Ezereal vehicle
controller.
'@

# --- 4/5  vehicle and entity models ----------------------------------------
Commit-Chunk 'models' @(
    'Assets/_Project/Models', 'Assets/RTS_24', 'Assets/Abrams',
    'Assets/LowPoly_M2', 'Assets/LowPolySoldiers_demo', 'Assets/LowPolySoldierDemo'
) @'
Vehicle and entity models

RTS 24, JLTV, Abrams, Bradley, drones, humans and soldiers. The unused
duplicates (Abrams_M1, LowPolyBradley) are excluded - see Docs/NOT_IN_GIT.md.
'@

# --- 5/5  everything else that is not ignored -------------------------------
Commit-Chunk 'remaining tracked content' @('.') @'
Design mockups, reference captures and any remaining project files

Whatever the .gitignore does not exclude. Environments, map data and the
HDRP terrain sample are deliberately absent; Docs/NOT_IN_GIT.md is the
inventory of what lives in separate storage instead.
'@

# --- summary ----------------------------------------------------------------
Write-Host '--- result -----------------------------------------------------' -ForegroundColor Cyan
git log --oneline
Write-Host ''
$files = (git ls-files | Measure-Object -Line).Lines
Write-Host "tracked files: $files"
git count-objects -vH | Select-String 'size-pack'
Write-Host ''
Write-Host 'Next, on github.com: create a new EMPTY repository (no README, no' -ForegroundColor Cyan
Write-Host 'license, no .gitignore), then run:' -ForegroundColor Cyan
Write-Host ''
Write-Host '    git remote add origin https://github.com/<you>/<new-repo>.git'
Write-Host '    git push -u origin main'
Write-Host ''
Write-Host 'If that push is rejected for size, send the commits one at a time:' -ForegroundColor Cyan
Write-Host '    git log --oneline --reverse        # note each sha, oldest first'
Write-Host '    git push origin <sha>:refs/heads/main     # repeat, in order'
Write-Host '    git push -u origin main'

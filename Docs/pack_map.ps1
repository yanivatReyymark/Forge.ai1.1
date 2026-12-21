# Packs the IsfaiaFull map - everything the map needs that is NOT in git - into one zip.
#
# Use it to (a) hand the map to someone who cloned the repository, and (b) back the map up,
# since git holds only the application. The item list was produced by walking every reference
# out of Assets/Scenes/IsfaiaFull.unity, so nothing the map uses is missing and nothing it does
# not use (UniSimData, the old Isfaia extraction, the rest of SRP) is carried.
#
# Usage (PowerShell, from anywhere):
#   & "C:\Projects\Unity Projects\Forge.ai1.1\Docs\pack_map.ps1"
#   & ".\Docs\pack_map.ps1" -OutFile "E:\Backups\IsfaiaFull_map.zip"
#
# Restoring on another machine - BEFORE opening the project in Unity the first time:
#   Expand-Archive -Path <zip> -DestinationPath <cloned project folder>
# The zip holds Assets\... paths, so it merges straight into the project.

param(
    [string]$ProjectRoot,
    [string]$OutFile
)

$ErrorActionPreference = 'Stop'

# Resolved here, not in the param defaults: $PSScriptRoot is empty while param defaults are
# evaluated in some hosts, which is exactly how an earlier script in this folder broke.
if (-not $ProjectRoot) {
    $here = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
    $ProjectRoot = Split-Path -Parent $here
}
$ProjectRoot = (Resolve-Path $ProjectRoot).Path
if (-not (Test-Path (Join-Path $ProjectRoot 'Assets'))) { throw "No Assets folder under '$ProjectRoot'." }

if (-not $OutFile) {
    $stamp = Get-Date -Format 'yyyyMMdd'
    # Next to the project, never inside it: a zip under Assets would be imported by Unity.
    $OutFile = Join-Path (Split-Path -Parent $ProjectRoot) "Forge.ai_MapPack_IsfaiaFull_$stamp.zip"
}

# What the map uses, relative to the project root. Folders are taken whole.
$items = @(
    'Assets/Scenes/IsfaiaFull.unity',
    'Assets/_Project/Extracted/IsfaiaFull',
    'Assets/Maps/IsfaiaFull',
    'Assets/RealscapeCore',
    'Assets/_Recovered',
    'Assets/SRP/HDRP/TerrainDemoScene_HDRP/Volumes/GlobalVolume.asset'
)

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Collect files: each item, its own .meta, and the .meta of every folder above it, so folder
# GUIDs survive the move (Unity would otherwise mint new ones).
$files = New-Object 'System.Collections.Generic.SortedSet[string]'
foreach ($rel in $items) {
    $full = Join-Path $ProjectRoot $rel
    if (-not (Test-Path $full)) { throw "Missing: $rel - nothing was written." }

    if (Test-Path $full -PathType Container) {
        Get-ChildItem -LiteralPath $full -Recurse -File | ForEach-Object { [void]$files.Add($_.FullName) }
    } else {
        [void]$files.Add((Get-Item -LiteralPath $full).FullName)
    }
    if (Test-Path "$full.meta") { [void]$files.Add((Get-Item -LiteralPath "$full.meta").FullName) }

    $parent = Split-Path -Parent $full
    while ($parent.Length -gt (Join-Path $ProjectRoot 'Assets').Length) {
        if (Test-Path "$parent.meta") { [void]$files.Add((Get-Item -LiteralPath "$parent.meta").FullName) }
        $parent = Split-Path -Parent $parent
    }
}

$totalBytes = ($files | ForEach-Object { (Get-Item -LiteralPath $_).Length } | Measure-Object -Sum).Sum
$drive = (Get-Item (Split-Path -Parent $OutFile)).PSDrive
Write-Host ("{0:N0} files, {1:N2} GB to pack -> {2}" -f $files.Count, ($totalBytes / 1GB), $OutFile)
if ($drive -and $drive.Free -lt $totalBytes * 1.05) {
    throw ("Not enough space on {0}: {1:N1} GB free, ~{2:N1} GB needed. Pass -OutFile on another drive." -f $drive.Name, ($drive.Free / 1GB), ($totalBytes / 1GB))
}

if (Test-Path $OutFile) { Remove-Item $OutFile }

$readme = @"
Forge.ai map pack - IsfaiaFull
Made $(Get-Date -Format 'yyyy-MM-dd HH:mm') from $ProjectRoot

1. Clone the Forge.ai1.1 repository.
2. BEFORE opening it in Unity, extract this zip into the cloned folder:
     Expand-Archive -Path <this zip> -DestinationPath <cloned folder>
3. Open with Unity 6000.3.16f1 exactly. The first import takes a while.
4. Press Play (it starts in the lobby), choose IsfaiaFull, Launch.
"@

# Fastest, not Optimal: almost all of the volume is PNG/TGA/FBX that is already compressed,
# so Optimal costs a lot of time for a few percent.
$zip = [System.IO.Compression.ZipFile]::Open($OutFile, 'Create')
try {
    $entry = $zip.CreateEntry('MAP_PACK_README.txt')
    $w = New-Object System.IO.StreamWriter($entry.Open())
    $w.Write($readme); $w.Dispose()

    $i = 0
    $rootLen = $ProjectRoot.TrimEnd('\').Length + 1
    foreach ($f in $files) {
        $i++
        $name = $f.Substring($rootLen).Replace('\', '/')
        if ($i % 200 -eq 0) {
            Write-Progress -Activity 'Packing map' -Status "$i / $($files.Count)  $name" -PercentComplete ($i * 100 / $files.Count)
        }
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $f, $name, [System.IO.Compression.CompressionLevel]::Fastest)
    }
}
finally {
    $zip.Dispose()
    Write-Progress -Activity 'Packing map' -Completed
}

# Verify: same number of entries (plus the readme) and same uncompressed size.
$check = [System.IO.Compression.ZipFile]::OpenRead($OutFile)
try {
    $entries = $check.Entries.Count - 1
    $bytes = ($check.Entries | Where-Object { $_.FullName -ne 'MAP_PACK_README.txt' } | Measure-Object -Property Length -Sum).Sum
} finally { $check.Dispose() }

if ($entries -ne $files.Count -or $bytes -ne $totalBytes) {
    throw "Verification FAILED: zip has $entries files / $bytes bytes, expected $($files.Count) / $totalBytes."
}
Write-Host ("OK - {0:N0} files verified, zip is {1:N2} GB: {2}" -f $entries, ((Get-Item $OutFile).Length / 1GB), $OutFile) -ForegroundColor Green

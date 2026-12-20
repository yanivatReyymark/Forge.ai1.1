# Forge.ai

A Unity 6 simulation framework for autonomous vehicle research. It drives instrumented vehicles
through photogrammetry-derived environments and produces synthetic multi-sensor output — visual,
segmentation, NIR, thermal, LWIR, LiDAR, INS and wheel odometry — for training and evaluating
perception systems.

---

## Executive summary

**What it does.** An operator picks an environment, a vehicle and a role on an entry screen, drives
through a real-world terrain reconstructed from drone photogrammetry, and the vehicle's sensor rig
writes synthetic imagery and telemetry to disk. Everything a perception stack would see, generated
under conditions you control.

**Where it stands.** Working and in daily use. Four environments ship, selectable at launch. Seven
sensor cameras plus INS, four wheel odometers and LiDAR render per vehicle. Recording is operator-
controlled, with a selectable rate. Sessions can be replayed with timeline scrubbing.

| | |
|---|---|
| Unity | 6000.3.16f1, HDRP 17.3.0 |
| Environments | Givat Nili, Givat Nili 2.0, Taiwan, Isfiya |
| Vehicles | RTS24 Truck, Electric Truck, JLTV |
| Sensors per vehicle | 7 cameras · INS · 4 odometers · 2 LiDAR |
| Output | `SensorsOutput/<timestamp>/` — CSV per sensor, frame folders per camera |

**The repository holds the application, not the maps.** The project is 9.3 GB on disk. Five files
exceed GitHub's hard 100 MiB per-file limit and can never be pushed. The environments, their
extracted terrain data and the map sources — 4.4 GB — therefore live in separate storage, and the
repository carries the ~2 GB that is actually code, prefabs, settings and vehicle models. This is
the same principle already applied to `Modular Houses`, extended. `Docs/NOT_IN_GIT.md` is the
inventory: what was left out, how large it is, and where each piece is restored from.

**Recent work (December 2026).** Three classes of defect were found and fixed, all project-wide:

- **The vehicle sank into the ground after a few metres, in every environment.** Two causes — the
  suspension could not hold the mass (force at ride height was 5,250 N per wheel against 8,584 N of
  weight), and physics was stepped at the render frame rate rather than a fixed step. Both fixed.
- **The vehicle could not climb.** All three prefabs shipped rear-wheel drive; they are now AWD,
  which doubles tractive force at the same torque. Braking, which was front-axle only, is now on
  all four wheels.
- **Operator tooling.** A start-position field on the entry screen, in-drive teleport with
  road-aligned heading, and temperature controls that appear only alongside the IR view.

**Known open items.** The LiDAR pipeline patch is still applied to URP rather than HDRP, which
means LiDAR output since the migration should be verified before it is trusted. Magenta geometry in
the imported scenes is missing material assets, not a shader fault, and those surfaces are
currently exported as terrain by the sensor passes. Both are detailed in `CLAUDE.md`.

---

## Requirements

- **Unity 6000.3.16f1**
- **HDRP 17.3.0** — migrated from URP; the embedded URP package is still required, see `CLAUDE.md`
- Input System, Cinemachine (3.1.6+), Netcode for GameObjects
- MicroSplat (licensed, embedded in `Packages/`)
- Windows 64-bit for builds

The environment scenes are **not** in this repository. Restore them from separate storage before
opening any of them — `Docs/NOT_IN_GIT.md` lists what goes where.

## Getting started

1. Open the project in Unity 6000.3.16f1.
2. Restore an environment from separate storage, or open
   `Assets/_Project/Scenes/Simulation.unity` (the placeholder environment, which needs the
   `Modular Houses` asset).
3. Press Play. The entry screen takes a vehicle name, a start position, an IP address, an
   environment and a vehicle type, and whether to connect as Host, Client or Viewer. Press
   **Launch Simulation**.

`Docs/Forge.ai_Operator_Guide_he.docx` is the two-page operator guide, with screenshots and the
full key map.

## Environments

Four photogrammetry environments, selected from a dropdown on the entry screen. Each scene carries
its own copy of the simulation rig, so switching is a plain scene load and any environment can be
opened and driven directly in the editor.

Scenes arrive from Realscape raw and enormous. Two editor tools do the whole import — **Slim
Scene**, then **Prepare Imported Environment** — and the order of their internal steps matters.
Both are documented in `CLAUDE.md` along with the traps they exist to avoid.

## Sensors

Each vehicle carries a sensor rig that renders independently of the main camera:

| Sensor | Output |
|---|---|
| VIS (front / back / left / right) | Ordinary colour imagery |
| Segmentation | Solid per-class colours, driven by `MaterialTag` |
| NIR | Albedo-modulated near-infrared reflectance |
| Thermal | Palette-mapped temperature |
| LWIR | Long-wave infrared with its own sensor model |
| LiDAR | Distance-encoded point cloud, streamed to VeloView |
| INS | Position and orientation, also streamed over UDP |
| Odometers | Per-wheel distance and RPM |

Segmentation, NIR and thermal are produced by HDRP Custom Passes built in code
(`SensorCustomPassSetup`), because the sensor cameras live in a prefab spawned at runtime. Material
classes come from the `MaterialTag` component; terrain is classified separately from its splatmap.
The rules governing those passes are load-bearing and documented in `CLAUDE.md` — read them before
touching the sensor path.

Recording is off by default and is switched on from the entry screen, with a selectable rate. When
enabled, each camera writes frames plus a CSV to `SensorsOutput/`. Expect ~30 → 21 FPS on the
driving node while recording.

## Vehicles

`RTS24 Truck`, `Electric Truck` and `JLTV`, selected from the entry-screen dropdown. Each is a
network prefab in `Assets/_Project/Prefabs/Network/` carrying its whole rig — controller, wheel
colliders, sensor cameras and LiDAR pivots. Adding one needs an entry in
`NetworkUIController.vehiclePrefabs`, an entry in `DefaultNetworkPrefabs.asset`, and a
`GlobalObjectIdHash` distinct from the others.

All three are 3500 kg, all-wheel drive, braking on four wheels. The suspension and drive figures
are derived rather than guessed; re-derive them together if the mass changes (`CLAUDE.md`).

## Driving and operator tools

| Key | Action |
|---|---|
| `W` `S` `A` `D` | Accelerate, brake, steer |
| `Space` · `Shift`/`Ctrl` · `Alt` | Handbrake · gears · engine |
| `M` · `F` | Free VOXI camera · focus on the vehicle |
| `T` · `[` `]` | Teleport the vehicle to a clicked point · turn it 15° |
| `C` | Hide the graphics and HUD |

Teleporting creates a discontinuity in the INS and odometry that cannot physically happen, so every
teleport is logged to `SensorsOutput/<run>/teleport_events.csv` with both endpoints.

## Replay

`SimulationMode` manages Play/Replay state, `SimulationRecorder` captures frames in FixedUpdate and
`RecordingPlayer` handles interpolated playback with timeline scrubbing.

## Building

Use **Tools > Build > Build Windows (versioned folder)**. It writes to
`Build/Forge.ai_v<version>/Forge.ai.exe`, taking the version from Project Settings > Player >
Version — the same single value shown on the entry screen and in the HUD.

## Project structure

```
Assets/_Project/
├── Prefabs/Network/   # Vehicle and UI network prefabs
├── Scenes/            # Simulation.unity (placeholder environment)
├── Scripts/
│   ├── Camera/        # SimulationCamera base, sensor cameras, LWIR, MaterialTag, custom passes
│   ├── Entities/      # Waypoint-following NPCs (drone, human, car)
│   ├── Network/       # Netcode setup, entry-screen UI, vehicle teleporter
│   ├── Replay/        # Recording and playback
│   ├── Sensors/       # ISensor, INSSensor, OdometerSensor, TeleportEventLog
│   ├── UI/            # HUD panels, camera tiles, teleport overlay, FPS counter
│   └── Utility/       # Layers, physics and logging config, road heading, camera gate
├── Editor/            # Scene slimming, environment preparation, UI installers, build tooling
├── Shaders/           # Segmentation / NIR / thermal / terrain replacement shaders
├── Models/            # Vehicle and prop models
└── Extracted/         # Per-environment terrain and textures (NOT in the repository)
Assets/Scenes/         # Environment scenes (NOT in the repository)
Assets/Reyymark/LiDAR/ # Third-party LiDAR sensor asset
Assets/Ezereal Assets/ # Third-party vehicle physics
Docs/                  # Operator guide, inventories, plans
```

## Not in this repository

The environments and their map data — 4.4 GB — live in separate storage, along with
`Assets/Modular Houses` (~3.2 GB, Asset Store) and Unity's HDRP terrain sample. Unused duplicate
models were dropped. `Docs/NOT_IN_GIT.md` is the full inventory with sizes and restore paths; keep
it current when anything moves.

## Further reading

- `CLAUDE.md` — architecture, the URP → HDRP migration, and the rules that fail silently if broken
- `Docs/NOT_IN_GIT.md` — what lives outside the repository and where it comes from
- `Docs/Forge.ai_Operator_Guide_he.docx` — two-page operator guide with screenshots
- `HANDOFF.md` — session log of faults found and decisions made, through December 2026


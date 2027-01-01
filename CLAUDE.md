# CLAUDE.md

Forge.ai — Unity 6 simulation framework for autonomous vehicle research, producing synthetic multi-sensor output (VIS, segmentation, NIR, thermal, LiDAR, INS, odometry).

## Quick Reference

- **Unity Version**: 6000.3.16f1 (render pipeline: **HDRP** — migrated from URP, see Render Pipeline Migration below)
- **Working Scene**: `Assets/Scenes/GivatNili060826.unity` (`_Project/Scenes/Simulation.unity` is the older placeholder environment)
- **Build**: `Tools > Build > Build Windows (versioned folder)` → `Build/Forge.ai_v<version>/Forge.ai.exe`
- **Version**: one source only — Project Settings > Player > Version (`bundleVersion`). `BuildVersionUI` reads `Application.version` for both the HUD and the entry screen, and `BuildTool` stamps it onto the build folder. Never hard-code a version string.
- **Releases**: every release is a version, and git and the app carry the same number. Before building: bump `bundleVersion` (`0.10` -> `0.11` -> ...), put the new number in the two guides (`VERSION` in `Docs/guide_src/mk.js`, then `build.sh`; subtitle of the operator guide), and commit as `v0.11: <what changed>`. Build, then tag the commit that was built: `git tag -a v0.11 -m "Forge.ai 0.11"`. Never move a tag - a fix after a release is the next version. `v0.10` is the first tag.

**Product identity**: `productName` is `Forge.ai` and `companyName` is `Reyymark`. Both are deliberately **fixed** — together they form the persistent data path (`AppData/LocalLow/Reyymark/Forge.ai`) that holds PlayerPrefs, including the operator's `SensorLoggingConfig` recording toggle and rate. Putting a version number into either would hand every release an empty settings folder and silently reset those. The version belongs on the build *folder*, which is what `BuildTool` does.

This project began as a copy of the earlier `Supermarket` project, split off once the HDRP migration was working so it could live in its own repository. That original remains on Unity 6000.2.2f1, on URP, and is still attached to the old remote. Nothing here should still carry the `Supermarket` name — it was renamed throughout (product/company settings, README, docs). The stale `Supermarket.sln` at the root is a Unity-generated leftover and is safe to delete; `Forge.ai.sln` is the current one.

## Architecture

**Layers**: Default (normal rendering) + Segmentation (CV output with solid colors)

**Cameras**: Main camera plus simulation cameras (VISCamera, SegmentationCamera, NIRCamera, ThermalCamera) that inherit from `SimulationCamera` base class. Each renders independently at configurable FPS with automatic timestamp tracking.

**Sensors**: Implement `ISensor` interface. See `Scripts/Sensors/`.

**Material tagging**: Use unified `MaterialTag` component to configure segmentation color, NIR reflectance, and thermal properties (temperature, emissivity). Includes presets for common materials. MaterialPropertyBlock applies per-object values.

**Entry screen**: the connection panel is styled by `Editor/EntryScreenSkin.cs` (`Tools > UI > Apply Entry Screen Skin`) rather than hand-authored, because **the screen exists twice** — as `Prefabs/Network/NetworkUI.prefab` and as a plain, non-instanced object in the Givat Nili scene. Edit one by hand and the other silently keeps the old look. The tool restyles in place, reusing the existing input fields, dropdown and buttons so their wiring survives, and it is idempotent. `Editor/EntryScreenIcons.cs` generates the three Connect As icons as sprite assets.

**Start position** is three editable fields on the entry screen, pre-filled from the scene's `VehicleSpawnPoint` (`Tools > UI > Add Start Position Fields`). `NetworkUIController.ApplyStartPosition` reads them just before `StartHost`/`StartClient` into `VehicleSpawnPoint.PositionOverride`, a static, because the vehicle does not exist until Netcode spawns it. Unparseable or unchanged input leaves the scene in charge. The override is cleared on every entry screen `Start`, so a coordinate never survives an environment switch into a map where it means nothing. Only position is editable — heading stays with the spawn point, which the preparer aligns along the road.

They sit on the **name row**, not a row of their own: the card is ~780 px tall and the content already runs to 700, so a fourth row would need ~95 px that is not there. The name row spends all 795 px on one truck name, so it splits at no cost. Any tool that clones an existing input field must strip the clone's **persistent** UnityEvent calls through `SerializedObject` — `RemoveAllListeners` only clears runtime delegates, and a coordinate field still wired to `OnChangeTruckName` renames the truck as you type, which breaks the viewer's find-by-name.

**A failed Launch now keeps the entry screen up.** `StartHost`/`StartClient` return false when the transport cannot start — on a host, almost always because UDP **7777** is already held by a running build, a second Editor, or a host shut down moments earlier. The panel used to be hidden regardless, so the only symptom was a black viewport reading "No cameras rendering" with no way back, because nothing had spawned. That reads as a rendering fault and is not one. `ShowLaunchFailure` keeps the screen and names the port.

Host / Client / Viewer are a **selection**, not three actions: they call `NetworkUIController.SelectRole`, and `OnClickLaunch` is what connects. `ConnectionRoleSelector` paints the selected card. Note that it stores its colours as serialized fields, so changing the defaults in C# does not reach a component that already exists — `EntryScreenSkin` sets them explicitly for exactly that reason.

The backdrop is the design PNG used whole; the real card is positioned to cover the card drawn inside it (bounds measured off the image, not eyeballed), so what shows through is the artwork, the title and the side HUD.

**Who gets which sensors**: `TruckNetworkSetup.Assign()` decides, from `isViewer = !IsOwner`. A viewer client gets the seven sensor cameras and no INS/odometers/lidar; a driving node (host, or a client owning the truck) gets the reverse — it drives, and does not pay to render cameras nobody is watching. The one exception is recording: `StartsActive()` also switches on any camera that opted into logging when `SensorLoggingConfig.Enabled`, because the camera GameObjects are active at instantiation and `SimulationCamera.OnEnable` has already created the CSV and frames folder by the time `Assign()` runs — switching them off afterwards left a full-looking output directory with a header row and zero frames. Expect ~30 → 21 FPS on the driving node while recording, since all seven cameras then render.

**Vehicles**: The player vehicle is a network prefab in `Prefabs/Network/` — `RTS24 Truck`, `Electric Truck`, `JLTV`. Each carries the whole rig: NetworkObject, the Ezereal controller, wheel colliders, the sensor cameras and the LiDAR pivots. The operator picks one from a dropdown on the entry screen; `NetworkUIController.ApplySelectedVehicle()` swaps `NetworkConfig.PlayerPrefab` before `StartHost`/`StartClient`, because Netcode reads it when the session starts. A new vehicle needs three things: an entry in `NetworkUIController.vehiclePrefabs`, an entry in `DefaultNetworkPrefabs.asset` (Netcode usually auto-adds this on import), and a `GlobalObjectIdHash` distinct from the others — duplicate hashes make the wrong vehicle spawn, and a prefab copied file-to-file inherits the source's hash until it is reimported.

Building one by copying an existing vehicle prefab is the cheap path, but the visual swap has two traps. Wheel meshes are driven by `EzerealCarController.UpdateWheel`, which writes `WheelCollider.GetWorldPose` **straight onto the mesh transform** — so the mesh must spin about its local X, and a model whose wheels spin about another axis needs an intermediate pivot to absorb the difference (the pivot takes the pose, the mesh keeps a fixed local correction). And any renderer moved out of the tagged subtree loses its `MaterialTag` and silently reverts to the ground class: on the JLTV the wheels had to be reparented onto pivots, which needed a second `MaterialTag` on the pivot group or the tyres segmented as terrain.

**Vehicle physics — two settings that made the vehicle sink into the ground**, in every environment, after a few metres. Both were project-wide, which is why no scene looked different:

- **The suspension could not hold the mass.** All three prefabs are 3500 kg on `spring: 35000`, `suspensionDistance: 0.3`, `targetPosition: 0.5`. Force available at ride height is `spring × target × distance` = 5,250 N per wheel against 8,584 N of weight — so the vehicle rode at ~82% compression and bottomed out on any bump, dragging its chassis box colliders. Now `spring: 60000` (9,000 N at ride height, ~48% compression) and `damper: 6500`. **Re-derive these together if the mass ever changes** — a spring that is merely "bigger" is not the fix; the number that matters is force-at-ride-height versus weight-per-wheel.
- **Physics stepped at the render frame time.** `SimulationScheduler` sets `Physics.simulationMode = Script` and drives physics from `Update`, so the step was `Time.deltaTime` — unbounded up to `Time.maximumDeltaTime` (0.333 s). At 60 km/h a 0.05 s step moves 0.84 m, further than the 0.52 m wheel radius, so a wheel's suspension raycast lands past the thin terrain collider and finds nothing. `SimulationScheduler.StepPhysics` now substeps at `Time.fixedDeltaTime` with a 16-step catch-up cap. The rigidbodies also went to `Interpolate` + `ContinuousDynamic`.

**Drive type, not horsepower, is what climbs a hill.** All three prefabs shipped as `driveType: -1`, which in Ezereal's `DriveTypes` enum is **RWD** (`RWD = -1, FWD = 1, AWD = 0` — the values are not in declaration order, so the serialized number is easy to misread). Two driven wheels on a 3500 kg vehicle give `2 × 1000 N·m ÷ 0.52 m` = 3,846 N against 34,335 N of weight, so it stalled on anything past ~6.4°. They are now `driveType: 0` (AWD): 7,692 N, ~12.6°, at the same `horsePower: 1000`. Raising torque is the weaker lever — +50% on RWD only reaches 9.5°, while AWD doubles the force for free. Grip is not the constraint either way; the rear axle alone has far more than the engine asks for.

**Braking is now on all four wheels**, at `rearBrakeBias` (0.6) of the front. Stock Ezereal braked the front axle only, so half the grip did no braking at all. The fix needed **both** methods, not just `Braking()`: `FixedUpdate` runs `Braking()` then `Handbraking()`, and `Handbraking()`'s else-branch reset the rear `brakeTorque` to 0 every frame the handbrake was released — so a rear brake written in `Braking()` alone would have been erased before the solver ever saw it. `Handbraking()` no longer has that else-branch; `Braking()` writes the rear unconditionally, including the zero.

**Teleport while driving**: `T` holds the camera and opens `TeleportOverlay`, a click in the view moves the vehicle there and **ends placement**, `[` / `]` turn it 15° at a time. Moving again is another `T` — the pointer is never held after the operator has got what they asked for. Heading snaps along the road via `Utility/RoadHeading.cs` when the environment gives evidence of one, and is left alone when it does not — the normal case on Taiwan and Isfiya, which the overlay says rather than snapping to an arbitrary direction. Turning works outside placement mode too, because placement ends on the pick; the panel reappears as a timed toast to show the result.

**The temperature sliders follow the enlarged camera.** `AtmosphereTempBar` and `BoxesTempBar` are scene controls for the LWIR image and are only readable against it, so `UI/ThermalControlsVisibility.cs` shows them only while an IR tile is enlarged and hides them otherwise. `CameraPanelMaximizer` publishes `Maximized` plus a `MaximizedChanged` event so it needs no knowledge of what follows it.

It toggles the two sliders' **own** GameObjects, not a container: they are direct children of `RightSide`, which also holds the camera panel, the sensors panel and the object list — hiding that takes the whole HUD with it. Both `LWIRCamera` and `ThermalCamera` count as IR; the boxes offset changes what either sees, while the ambient slider is LWIR-only and so is present but inert on a maximized `ThermalCamera`. The sliders live in the **lobby's** HUD (`Tools > Scene > Lobby > 3. Copy IR Sliders Into Lobby` copies them from `GivatNili110926`, where they were authored), so every map has them. `GivatNili110926` still carries its own copy under its parked `[standalone] Canvas`; `ThermalControlsVisibility` skips anything under a `[standalone] ` root, or it would toggle that invisible copy. `BoxesTemperatureBarUI` re-collects the `ThermalBoxes` root lazily, because the slider outlives every map.

**IR calibration targets** (ten LWIR reference boxes + two 500 °C hot balls) are placed in any map by `Tools > Sensors > Thermal Boxes > Place Calibration Targets...` (`Editor/ThermalTargetsPlacer.cs`, building through `ThermalBoxesSetup.BuildAt`), from a lat/lon converted through the map's `Georeference` (Unity x = east, z = north) or from the Scene View pivot. The roots must stay named `ThermalBoxes` / `HotBalls` - the boxes slider finds them by name.

**Small windows**: the lobby Canvas scales with `Expand` (not match-height), so the whole 1920x1080 layout stays on screen at any window size or aspect; with match-height a narrower window pushed the right-hand camera tiles off screen. The IMGUI overlays (driver label, ArduPilot monitor, F8 panel) call `UI/UiScale.Apply()` first in `OnGUI` - all of them, because they stack on each other's `Bottom` values. `DebugFrustumOverlay` stays in raw screen pixels.

**Freezing the camera needs `Utility/CameraInputGate.cs`, not a disabled component.** `CinemachineUIInputBlocker` re-enables `CinemachineInputAxisController` from its own `Update` every frame, so anything that switched it off externally is overruled on the next frame. Both camera paths — Cinemachine and `FreeVoxiCameraController`'s mouse look — consult the gate instead. It counts holds rather than storing a bool, so two holders cannot hand the camera back while the other is still using the pointer, and `OnDisable` calls `ReleaseAll` so a scene load mid-placement can never leave the camera permanently frozen.

**Every teleport is logged as a discontinuity** by `Sensors/TeleportEventLog.cs`, to `SensorsOutput/<run>/teleport_events.csv` alongside the sensor CSVs and against the same clocks, carrying both endpoints plus distance and angle turned. A teleport puts an event in the INS and odometry that cannot physically happen, and nothing downstream can tell it from a tracking glitch by looking at the numbers. The console warning fires whether or not recording is on; the CSV is written only when it is.

Three things make this more than a transform assignment, all handled in `VehicleTeleporter.Place`: velocity carries over (a vehicle moved at speed drives off or rolls on arrival), `Interpolate` smears the vehicle visibly across the map for a frame unless it is cleared and restored *the next* frame, and the WheelColliders arrive still holding the previous frame's motor/brake torque and suspension state. The pick is a `RaycastAll` that skips the vehicle's own colliders — the camera is mounted on the vehicle, so a plain `Raycast` hits its own bonnet.

`RoadHeading` is deliberately **not** shared with `EnvironmentPreparer`'s road detection even though the evidence is the same. The editor tool searches a whole map for somewhere to start, so it carries seeds, a grid, clearance tests and scoring; here the point is already chosen and only the direction is left. `TeleportOverlay` builds its canvas in code and installs itself via `RuntimeInitializeOnLoadMethod`, for the same reason the sensor passes are built in code: anything authored by hand has to be re-authored in every environment scene. `Q`/`E` and the arrow keys are already bound in `Ezereal Car Controller.inputactions` — hence the brackets.

`TruckNetworkSetup.SettleOnGround` is the runtime backstop: it corrects the spawn *height* against a downward ray (ignoring the vehicle's own colliders — it is still at its prefab coordinate when `OnNetworkSpawn` runs) when the authored point has sunk below the surface or floats above it. A re-imported environment arrives at a slightly different elevation, and a spawn even slightly under the surface starts the vehicle inside the collider, which looks identical to being stuck.

The spawn must move the **Rigidbody**, not just the transform (`TruckNetworkSetup.PlaceAt`). Netcode
instantiates the vehicle at the prefab's (0,0,0); with interpolation on, a transform-only write is
overwritten by the body's stale pose on the next step. Harmless where the origin is near the ground;
on IsfaiaHDRP (terrain at y = -1000) the origin is 33 m underground and the vehicle fell forever while
the spawn log looked perfect. `SettleOnGround`'s ray also starts 5 km up: terrain colliders are
one-sided, so a ray starting underground finds nothing.

**ArduPilot SITL bridge** (`Scripts/Control/ArduPilotBridge.cs`, lobby switch `ARDUPILOT`): Forge is the physics backend of ArduPilot Rover over its JSON SITL protocol - 40-byte 16-channel packets in on `127.0.0.1:9002`, a JSON state reply (quaternion `[w,x,y,z]` FRD->NED, gyro, specific force, NED position/velocity) back to the sender. Start SITL with the `--home` shown on the monitor (the map's `Georeference` origin).

- **Hard lockstep.** While SITL is connected the bridge owns the physics clock through `SimulationScheduler.PhysicsOwner`: each new frame applies the command, advances physics by exactly `1/ardupilotStateHz` via `SimulationScheduler.Simulate`, and replies. It never runs ahead of real time, catches up (up to 8 frames, 10 ms budget per rendered frame) when behind, and the always-on monitor (top left - the right side is camera tiles; hidden while the F8 panel is open, except on a fault) shows the real-time factor. `ardupilotStateHz` / `ardupilotCommandHz` (default 60) are in `config.json`.
- **The car's controls must follow sim time too.** Ezereal applies torque in `FixedUpdate`, which runs on wall time, not on `Physics.Simulate` calls. Under lockstep `EzerealCarController.externalClock` silences `FixedUpdate` and the bridge calls `StepControls(dt)` before every substep - otherwise commands reach the wheels a render frame late and `Slowdown` keeps bleeding velocity while physics is paused. `externalClock` also makes Ezereal **ignore keyboard input** (including `StartCar`, bound to *holding Alt* - which Alt+Tab does, switching the engine off under the autopilot), and `Engage` restarts the engine and clears the handbrake. Under it, reverse throttle stays proportional instead of Ezereal's full-power on/off.
- **Throttle is a speed command, not a pedal.** ArduPilot's speed controller assumes a fixed throttle settles at a fixed speed (feed-forward `CRUISE_THROTTLE` at `CRUISE_SPEED`); Ezereal maps input to torque, so any positive throttle keeps accelerating. `ApplyActuators` emulates a motor with back-EMF - effort = (throttle - speed / `ardupilotFullThrottleSpeed`) x 4, braking when faster than commanded - and neutral below 0.5 m/s holds the brake (otherwise the rover rolls away from its destination on any slope). `Docs/forge_rover.param` carries the matching Rover parameters for the RTS24 (2.6 m wheelbase, 30 deg lock -> `TURN_RADIUS` 4.5, `ATC_STR_RAT_FF` 2.2 - the 0.2 default asked for ~11 % lock). Lockstep must be >= 90 Hz: Rover refuses to arm when its IMU rate is below 1.8 x its 50 Hz loop.
- **Order matters: Forge first, then SITL.** ArduPilot's clock only moves when Forge steps it, so with Play stopped Mission Planner hangs on parameter reads/writes. A SITL left running across a Forge restart reattaches with a clock that jumped back - restart it. The first frames after SITL boot are followed by >1 s of silence (parameter load), hence a 30 s startup timeout for the first 5 s of sim time.
- **Ground stations - started from the lobby.** The `ARDUPILOT` switch cycles OFF / MISSION PLANNER / QGC / MP + QGC / MANUAL SITL (`PlayerPrefs` `Forge.ArduPilotMode`). For the three ground-station choices `Control/SitlLauncher.cs` starts ArduRover SITL itself once the bridge knows the map's home (`ArduPilotBridge.HomeLocation`) - Mission Planner's Simulation tab keeps losing the `json` model - and the chosen app(s); it kills any stray ArduRover first and its own SITL on leaving Play (`Application.quitting`), so a stale SITL can never reattach. Ports: SERIAL0 `tcp:5760` (Mission Planner: TCP / CONNECT), SERIAL1 `udpclient:127.0.0.1:14550` (QGC auto-connects). **Both apps grab UDP 14550 at startup and only one gets it** - QGC then shows "UDP Link Error ... address is protected" - so QGC is started first and Mission Planner 8 s later; QGC alone with Mission Planner already open will not connect. Working folder is Mission Planner's `sitl\json`, so parameters and mission are shared. **SITL gets `--defaults rover.parm,Docs/forge_rover.param`** - the later file wins, so Forge's tuning beats the stock SITL rover's 5 m/s / 30 % cruise and 1000-2000 servo ends, which had the truck running the field loop at 4.4 m/s in arcs wider than the loop. Values saved in eeprom still override defaults (`start_sitl.bat wipe` resets). `BuildTool` copies the param file next to the exe. Paths: `sitlFolder` / `missionPlannerExe` / `qgcExe` in `config.json`. `Docs/start_sitl.bat` does the same by hand (MANUAL SITL).
- `ArduPilotBridge.RequestDriveEnabled` / `RequestResume` drive the F7 switch and Resume from editor tooling (logged as remote changes).
- **F6 swaps the driver during the run** (the lobby switch is only the start state). With SITL connected, `ManualOverride` hands the vehicle to the keyboard while **lockstep keeps running** - ArduPilot keeps receiving state, so its EKF follows the vehicle and the hand-back (F6 again, which also sets F7 to allowed) is seamless; its commands are simply not applied. This needs `EzerealCarController.keyboardOverride`, because `externalClock` otherwise makes Ezereal ignore the keyboard. Started with ArduPilot OFF, F6 brings it up for this run (SITL + the ground station last chosen in the lobby, QGC by default) without changing the lobby setting.
- **Drive inhibit:** the vehicle follows ArduPilot only when the operator allows it (**F7**) *and* ArduPilot is armed, read as a valid throttle pulse - so set `MOT_SAFE_DISARM=1` on the Rover, or a disarmed Rover still sends trim and looks armed. Otherwise neutral steering and throttle with the brake on, and state keeps flowing.
- **Faults** (malformed packet, sequence gap, conflicting repeat) inhibit the drive and **pause physics** until the operator presses **Resume** on the monitor. **Silence is not a fault**: 1 s with no frame after a reply (30 s during the first 5 s of a session) is what closing SITL looks like, so it is a *disconnect* - the bridge brakes the vehicle to rest (`Control.Stopping`, orange STOPPING label), gives physics back to the scheduler and the vehicle back to the keyboard, and the next SITL connects with no Resume. An identical repeated frame is answered from cache without advancing time; a frame counter going backwards is a SITL restart and resets sim time. Everything goes to `SensorsOutput/<run>/ardupilot_log.csv`.
- **`UI/DriverLabel.cs`** puts a large label top-left saying who has the vehicle - you (keyboard), ArduPilot (driving or holding), ROS 2 `/cmd_vel`, or nobody (paused). Under lockstep the keyboard is silently ineffective, so this is not left to inference. It stacks under the F8 panel; the ArduPilot detail panel stacks under it (`DriverLabel.Bottom`).
- Known gap: other sensors and the cameras still timestamp with `Time.time`, so below real-time x1.0 their clock and ArduPilot's drift apart. `Docs/fake_sitl.ps1` exercises the bridge without ArduPilot (`-Repeat`, `-Gap`, `-Disarmed`).

**ROS 2 sensors** (`Scripts/Sensors/Ros2SensorPublisher.cs`, self-installing, only with the lobby's ROS 2 switch on): `/imu/data` (`sensor_msgs/Imu`, 100 Hz, sampled on physics substeps through `SimulationScheduler.AfterPhysicsStep`), `/lidar/points` (`PointCloud2`, one message per revolution, motion-compensated, thinned if denser than a real HDL-32E), `/gps/fix` (`NavSatFix` through the map's `Georeference`) and `/tf` (`map` ENU -> `base_link` -> `imu_link`, `lidar_link`). All stamps come from `SimClock`, which advances only with physics. The older `/imu/pose` (x north, y west) and `/wheel_odom` (custom `wheel_msgs`) stay as they were; the LiDAR's UDP stream to VeloView runs in parallel.

- **LiDAR distances are 2 mm counts** (`WriteDistanceShader`: `distance / 0.002`), and `LidarSensor` points its camera at azimuth **+ 180**. The ROS 2 path in `SensorTransmitor.cs` ignores both - half scale, mirrored - so leave that component on UDP.
- **The vehicles' LiDAR is deliberately one forward unit: 120 degrees wide, -20..+20 vertical, 128 beams sent as a Velodyne VLS-128** (`LidarSensor.model` 1, product id 0xA1; a real one is 360 / -25..+15 with uneven beams) - do not "fix" it. `/lidar/points` uses the real angles; VeloView needs `Docs/Forge_LiDAR_VeloView.xml`: 128 even beams from -19.84 to +19.84 and a 2 mm distance unit, because Forge sends 2 mm counts where a real VLS-128 sends 4 mm. Checked against raycasts: road and walls agree to about 1 cm from 5 to 18 m. The 16-bit count tops out at 131 m. One section is rendered per frame, 20 per revolution: rate = FPS / 20.
- **Foxglove** needs no WSL: `Docs/install_foxglove_bridge.bat` once (RoboStack, `C:\forge_ros` - a path with a space breaks the `ros2` command), then `Docs/start_foxglove_bridge.bat` and `ws://localhost:8765`.
- **User package**: `Docs/pack_release.ps1 -Zip -Replace` packs Forge, SITL, QGC, VeloView and a standalone Foxglove bridge that needs no Conda. Rebuild that bridge (`Build/FoxgloveBridge`, not in git) with `python Docs/make_foxglove_bridge.py` whenever `C:\forge_ros` is updated. The FOXGLOVE and VELOVIEW buttons (`Control/ViewerLauncher.cs`) open the viewers configured: VeloView through `Docs/forge_veloview.py` (`--script`, live stream + calibration, log in `%TEMP%\forge_veloview.log`), Foxglove by starting the bridge hidden and opening a `foxglove://` link - a link cannot carry a layout file, so that is imported once by hand. VeloView needs `Docs/Forge_LiDAR_VeloView.xml` as its calibration - see the LiDAR note above. The user-facing guide is built from `Docs/guide_src` (`build.sh`; text in `mk.js`, screenshots in `s/`, marks in `ann.py`) into `Docs/Forge.ai_Installation_Guide_he.docx` and its PDF, `Docs/Forge.ai_User_Guide_he.pdf` - change the source, not the docx; the USER GUIDE button (`UI/UserGuideButton.cs`, F1) opens the package's copy, else the one `BuildTool` puts beside the exe; Foxglove itself is not redistributed. `Docs/make_qgc_map.py <isfaia_ortho.png>` builds `Build/QgcMap/isfiya.qgctiledb` (not in git - Realscape imagery), the offline aerial map for QGC (under 5 MB), anchored to IsfaiaFull's Unity coordinates by matching the photo to the terrain textures (8 cm rms); QGC needs a non-empty Custom Map URL to show it, even though every tile comes from the import.
- `SimulationScheduler.StepPhysics` splits the frame into equal substeps that add up to it. It used to round up to whole fixed steps, which ran physics ~7 % fast at 71 FPS.

**Segmentation workflow**: Add `MaterialTag` → set segmentation color → run `Tools > Clone All Renderers for Segmentation` → SegmentationCamera outputs to RenderTexture.

**NIR workflow**: Add `MaterialTag` → select NIR preset or set custom reflectance (0-1) → NIRCamera renders albedo-modulated grayscale to RenderTexture.

**Thermal workflow**: Add `MaterialTag` → select thermal preset or set custom temperature/emissivity → ThermalCamera renders palette-mapped thermal output via HDRP Custom Pass Volume.

**Terrain workflow**: Unity Terrain has **no Renderer**, so it cannot carry a `MaterialTag` — there is no MaterialPropertyBlock to write class values into. `SensorCustomPassSetup` therefore adds a third custom pass per sensor camera that classifies terrain from its own splatmap, via `Shaders/TerrainSensorReplacement.shader`. Four rules there are load-bearing:

- That pass overrides the **shader**, never the **material**. Overriding the material discards the per-chunk textures the terrain system binds, `_Control0` reads empty, and the whole terrain collapses to one class.
- Its class values are plain uniforms fed by `SensorCustomPassSetup.PushTerrainClassValues()` via `Shader.SetGlobal*`, **not** `UnityPerMaterial` properties. Under shader override the terrain keeps `HDRP/TerrainLit`, which does not declare them, so per-material values read back as zero — which first showed up as the entire terrain rendering solid black.

- **The thermal palette has to be published as a global too**, by `SensorCustomPassSetup.PublishThermalPalette()`. `_PaletteLUT` is a *material* property on `ThermalReplacement.shader`, so ordinary geometry maps temperature to colour correctly — but the terrain shader cannot read material properties for the reason above, so it declares `_PaletteLUT` as a plain uniform. While nothing filled it, Unity substituted its default grey texture and terrain rendered a flat `rgb(128,128,128)` at every temperature, next to correctly coloured geometry. The temperatures were arriving all along; they were being looked up in a grey palette.
- **The three passes must draw disjoint sets of renderers.** The terrain chunks sit on a dedicated `Terrain` layer (`Layers.Terrain`); the terrain pass is restricted to that layer, and the two material-override passes explicitly exclude it. A shader override applies to *every* renderer its pass draws, and a renderer with no `_Control0` samples 0 and so classifies as ground — so a terrain pass with a wider mask silently repaints the entire scene as ground, drawn straight over the correct per-material result. Put **only the chunk GameObjects** on that layer: roads, buildings and windows are parented *under* the chunks and have to stay on their own layers, or they get repainted too.

Layer→class mapping lives in the constants at the top of `SensorCustomPassSetup`; splatmap channel R is terrain layer 0 (ground) and G is layer 1 (vegetation).

**Untagged geometry falls back to the sensor material's own values**, which are therefore set to the ground class. Anything without a `MaterialTag` reads as ground.

**`MaterialTag` writes its property blocks from `Awake`/`OnEnable` only.** Outside play mode neither has run, so every renderer falls back to the override material's own values — which *are* the ground class — and a sensor rendered in the Editor comes back a uniform ground colour indistinguishable from a broken pass. Call `MaterialTag.ApplyNow()` on every tag first when rendering a sensor camera in edit mode.

## Render Pipeline Migration (URP → HDRP — done, verified)

Migrated to HDRP to support photorealistic scenes/terrain generated from drone photogrammetry point clouds (higher fidelity than URP allows).

**Verified working in the Editor:** all three sensor cameras produce correct output (segmentation shows distinct class colours; NIR shows bright vegetation / dark asphalt; thermal shows a correct palette mapping), the three replacement shaders compile with 0 errors, and 0 URP materials remain outside the backup folders.

Details and the traps encountered:

- `com.unity.render-pipelines.high-definition` (17.3.0) added to `Packages/manifest.json`. **URP is still present, and deleting its manifest entry does nothing** — it lives as an *embedded* package in `Packages/com.unity.render-pipelines.universal` (61 MB, `"source": "embedded"` in `packages-lock.json`), so Unity includes it whatever the manifest says. It is embedded because the LiDAR asset's `Tools > RenderPipeline > Lidar asset URP Adjustment` copied it there in order to patch `UniversalRenderPipeline.cs`. The leftover `UniversalAdditionalCameraData` components have now been stripped (25 of them, across the three vehicle prefabs and one Ezereal sample), so that part of the hazard is gone.
- Cinemachine had to go to **3.1.6**: 3.1.5 fails to compile when HDRP and URP are both installed (`DepthOfField` has no `aperture`/`focalLength`), which blocks the whole Editor — including the HDRP Wizard.
- `SegmentationRendererFeature`, `NIRRendererFeature`, `ThermalRendererFeature` (URP `ScriptableRendererFeature`s in `Scripts/Camera/{Segmentation,NIR,Thermal}/`) are obsolete under HDRP. Their job — draw every renderer with an override material into one dedicated camera — is now done by an **HDRP `CustomPassVolume`** (Camera mode + `DrawRenderersCustomPass`). These three scripts can be deleted once HDRP is the only active pipeline.
- **`Scripts/Camera/SensorCustomPassSetup.cs`** builds that volume **in code**, not by placing a Custom Pass Volume in the scene. This is deliberate: the sensor cameras live inside `Prefabs/Network/*.prefab`, which `NetworkManager` spawns at runtime (`RTS24 Truck` is the `PlayerPrefab`), so there is no scene object to drag a Target Camera reference onto. `SimulationCamera.ConfigureCamera()` on each sensor camera calls `SensorCustomPassSetup.Create(...)` during `Awake`.
- The URP sensor renderers worked by setting the renderer's Opaque/Transparent layer masks to 0 (so the normal scene draw contributed nothing) and letting the renderer feature draw everything with the override material. The HDRP equivalent, handled by `SensorCustomPassSetup`, is per-camera custom **Frame Settings** (`HDAdditionalCameraData.customRenderingSettings`) that disable `TransparentObjects`, `Postprocess`, fog/decals/shadows/SSAO/SSR etc. while keeping `CustomPass` enabled.
- **Do NOT disable `OpaqueObjects` on the sensor cameras.** It is the intuitive translation of the URP zeroed-layer-mask trick, and it silently breaks the sensor: the `DrawRenderersCustomPass` then produces nothing and the render texture comes back containing only the sky. Verified empirically — flipping `OpaqueObjects` back on made segmentation render correctly (green foliage / red road). Opaque geometry is therefore drawn normally and then fully overdrawn by the custom pass at `BeforeTransparent`; that costs one extra draw but is correct. `TransparentObjects` must stay off, or real transparent surfaces would paint over the finished sensor image.
- HDRP ignores `Camera.clearFlags` / `Camera.backgroundColor`; the background comes from the sky in the Volume. `SensorCustomPassSetup` sets `HDAdditionalCameraData.clearColorMode = Color` and `backgroundColorHDR` so the sensor cameras get the intended solid background instead of sky.
- **The sensor backgrounds are geometry, not sky.** The scene has a sky dome mesh (`SM_Sky`) with its own `MaterialTag` — segmentation white, NIR 0.05, thermal −30 °C — so the custom pass draws it like any other tagged object. Segmentation's white background, NIR's black one and thermal's cold blue one are all the authored sky *class*, not a clear-colour bug. To change them, edit the `MaterialTag` on `SM_Sky`.
- `SegmentationCamera`/`NIRCamera`/`ThermalCamera` no longer depend on `UniversalAdditionalCameraData`/renderer index; they require `HDAdditionalCameraData` and expose `_overrideMaterial` + `_layerMask` fields that must be assigned in the truck prefabs (`SegmentationMaterial.mat` / `NIRMaterial.mat` / `ThermalMaterial.mat` in `_Project/Settings`).
- HDRP selects the override pass **by name**, not index (`DrawRenderersCustomPass.overrideMaterialPassName` → `Material.FindPass`). The pass names the cameras pass in are `"Segmentation"`, `"NIR"`, `"Thermal"`, matching the `Name "..."` declaration of the first pass in each replacement shader — renaming a pass in those shaders breaks the sensor silently unless the `PassName` const is updated too. Each replacement shader also still carries a second, now-unused `ForwardOnly` pass (harmless leftover; safe to delete).
- `SegmentationReplacement.shader`, `NIRReplacement.shader`, `ThermalReplacement.shader` were ported to HDRP and **verified to compile with 0 errors** in the Editor. Specifics worth knowing before touching them:
  - Includes are core `Common.hlsl` + **HDRP's `Runtime/ShaderLibrary/ShaderVariables.hlsl`**. Core's `SpaceTransforms.hlsl` alone is not enough — it expects the pipeline to have defined `UNITY_MATRIX_M`, so using it produces "undeclared identifier 'UNITY_MATRIX_M'".
  - Tags are `"RenderPipeline" = "HDRenderPipeline"` and `"LightMode" = "SRPDefaultUnlit"`.
  - Each shader now has exactly **one** pass. The old duplicate second pass was deleted: it did not compile, and an override material only ever uses the single pass resolved by `FindPass`.
  - HDRP has no `ComputeScreenPos`. `ThermalReplacement` derives screen UVs in the fragment stage as `input.positionCS.xy * _ScreenSize.zw` (`_ScreenSize` = width, height, 1/width, 1/height).
  - HDRP renders **camera-relative**, so `TransformObjectToWorld` returns a camera-relative position. `ThermalReplacement`'s atmospheric-attenuation distance uses `GetCurrentViewPosition()` (0 under camera-relative rendering) rather than `_WorldSpaceCameraPos`, which would subtract the camera offset twice.
### Material conversion (done)

Unity's built-in Render Pipeline Converter only handles Built-in→URP and Built-in→HDRP, **not** URP→HDRP, and Amplify Shader Editor is not installed, so the Modular Houses shaders could not be re-exported. Two editor scripts cover the gap. Both back every material up before touching it, and both call `HDMaterial.ValidateMaterial` at the end — without that, HDRP does not rebuild keywords/render queue and materials render wrong even when their properties are correct.

- **`Editor/URPToHDRPMaterialConverter.cs`** (`Tools > RenderPipeline > Migrate Vehicle Materials to HDRP Lit`) — converts any `Universal Render Pipeline/Lit` material under `Assets`, remapping `_BaseMap`→`_BaseColorMap`, `_BumpMap`→`_NormalMap`, `_EmissionColor`/`_EmissionMap`→`_EmissiveColor`/`_EmissiveColorMap`, etc. Backs up to sibling `_URP_Backup` folders.
- **`Editor/HDRPGlassTuner.cs`** (`Tools > RenderPipeline > Tune HDRP Glass Materials`) — post-migration pass over transparent HDRP/Lit materials. The converters copy source values faithfully, which is correct as a *conversion* but leaves glass wrong: several glass materials carried **metallic 0.45–0.87**, which URP's simpler lighting hid and HDRP does not — a near-metallic transparent surface reads as an opaque milky sheet. Sets metallic 0 (glass is a dielectric), smoothness 0.9, and clamps alpha to 0.05–0.25 *only when there is no base map* (a map drives per-pixel alpha and must not be overridden). **Run this after either migration; re-running a migration resets it.** Idempotent.
- **`Editor/ShaderMigratorHDRP.cs`** (`Tools > RenderPipeline > Migrate Modular Houses to HDRP Lit`) — the HDRP counterpart of the existing `ShaderMigrator.cs` (which did the same job for the URP move). Flattens `M_BlendMaster`, `M_Foliage`, `M_Generic`, `M_Glass`, `M_Standart`, `M_Emissive`, `M_SkyMaster` plus stray URP/Built-in `Standard` materials onto HDRP/Lit. Backs up to sibling `_PreHDRP_Backup` folders.

Result: **0 non-HDRP renderer slots in `Simulation.unity` and 0 URP material assets left in the project** (~38,700 slots now on HDRP/Lit).

**Gotcha — tiling is not just the obvious property.** `M_BlendMaster` computes its UVs as `(uv0 * _Tiling + _Offset) * _Mat1_UV`, so the effective scale is `_Tiling * _Mat1_UV` and the offset is `_Offset`. Reading only `_Mat1_UV` (the obvious-looking one) left 16 materials — mostly roofs, which tile 2-3x vertically — at the wrong texture scale. Always read the shader's actual UV math rather than guessing from property names.

**Gotcha — surface type is not carried by property copying.** Transparency lives in a *different* property on every source shader (`URP/Lit._Surface`, Built-in `Standard._Mode`, `M_Glass._Opacity`), so a converter that only copies maps and colours turns all glass opaque — every windscreen and window rendered as a solid white polygon. `ApplySurface` now reads each source's own flag and calls `HDMaterial.SetSurfaceType` / `SetAlphaClipping`. It runs *after* `SetBase`, because `SetBase` forces alpha to 1 and transparent materials need their original alpha restored on top of that.

**Gotcha — Base Color alpha means opposite things with and without a map.** Two bugs, opposite directions, same property:

- *With* a base map, the map supplies alpha and the colour property is only an RGB tint whose alpha is meaningless leftover (`M_Foliage._Grass_Color` is `(1,1,1,0)`). HDRP multiplies the two before the alpha test, so copying that 0 clipped every pixel — all foliage rendered as bare branches.
- *Without* a base map, the colour property **is** the surface and its alpha is deliberate. `Collision.mat` (the convex-hull meshes on vehicles and poles) is grey with alpha 0 precisely so the hulls stay invisible. Blanket-forcing alpha to 1 popped 16 collision hulls into view as large boxes floating around the vehicles.

`SetBase` therefore forces `baseColor.a = 1` **only when a base map exists**, and when there is no map and alpha is 0 it turns on alpha clipping to preserve the "invisible on purpose" intent (HDRP ignores alpha on Opaque surfaces, so the alpha value alone is not enough). `ConvertGlass` / `ApplySurface` set their own alpha afterwards.

**Gotcha that bit twice — `Material.HasProperty` ignores type.** It returns true when the *name* exists, whatever its declared type. These shaders reuse names across types (`M_Generic._Metallic` is a **texture**, `M_BlendMaster._Mat1_UV` is a **Range**, not a vector), so reading them with `GetFloat`/`GetVector` throws "doesn't have a float/color property" and silently yields a default. `ShaderMigratorHDRP` resolves the declared type first via `shader.FindPropertyIndex` + `shader.GetPropertyType`; `ShaderMigrator.cs` still has the naive helpers and would need the same fix if it is ever run again.

Known fidelity loss, accepted deliberately because Modular Houses is a placeholder for the photogrammetry environments:

- `M_BlendMaster` vertex-colour blending between two layers is gone — only the Mat1 layer survives (99 materials). Rebuild on `HDRP/LayeredLit` (available in-project) if this environment turns out to be long-lived.
- Standalone AO/Metallic textures are not migrated: HDRP/Lit expects them packed into a Mask Map (R=Metallic, G=AO, B=Detail, A=Smoothness). Affected materials are named in the console warnings.
- Emissive intensities were carried over as raw nits and need re-tuning by eye (HDRP uses physical light units).
- `Branch_01` (`Nature/Tree Soft Occlusion Leaves`) was not recognised and is still unconverted.
- `Glass.mat` was set to Transparent but its blend mode was not carried over.
- **`Assets/Reyymark/LiDAR`** (third-party LiDAR sensor asset) has its own, separate mechanism, and **it has not been migrated.** `PipelineAdjustment.cs` copies a render pipeline package out of `Library/PackageCache` into `Packages/` (embedding it) and patches that pipeline's `Render()` to intercept any camera named `"Name|$|ShaderName"` and draw it with an override shader directly, bypassing the normal pipeline. `LidarSensor.cs:106` creates exactly such a camera: `"Sensor Camera|$|Sensor/WriteDistanceShader"`.

  The HDRP adjustment **is** in place: HDRP is embedded in `Packages/` with the patch at the top of `HDRenderPipeline.Render()`, which pins the project to that HDRP copy. (Earlier versions of this file said it was missing.)

  This does not conflict with the Custom Pass Volume approach above, as long as Segmentation/NIR/Thermal camera GameObjects are never named with the `|$|` pattern — they fall through to the normal HDRP render path where Custom Pass Volumes apply.
### Still open

- `M_BlendMaster` vertex-colour blending (99 materials) — the accepted fidelity cost. Rebuild on `HDRP/LayeredLit` if Modular Houses turns out to be long-lived rather than a placeholder.
- Standalone AO/Metallic textures need repacking into HDRP Mask Maps (affected materials are named in the migration console warnings).
- Emissive intensities carried over as raw nits; HDRP uses physical light units, so these need re-tuning by eye.
- Lighting in general has not been re-tuned for physical units.

### Editor gotchas worth remembering

- **The HDRP Wizard menu item stays greyed out until an HDRP Asset is assigned**, and any compile error anywhere in the project also disables it. Assign the asset first, then open the Wizard.
- In Unity 6 the Graphics settings field is called **Default Render Pipeline** (it was "Scriptable Render Pipeline Settings" in older versions).
- **Per-Quality-Level render pipeline overrides beat the Graphics default.** Setting only Graphics leaves the old pipeline active if the current Quality Level still overrides it — check Project Settings > Quality as well.

## Project Structure

```
Assets/_Project/Scripts/
├── Camera/           # SimulationCamera (base), VISCamera, MaterialTag, Segmentation/, NIR/, Thermal/
├── Entities/         # WaypointPatroller, DronePatroller, HumanPatroller, CarPatroller
├── Replay/           # SimulationMode, SimulationRecorder, RecordingPlayer, ReplayModeController
├── Sensors/          # ISensor, INSSensor, OdometerSensor
├── UI/               # CameraUI, FPSCounter, SensorsPanelUI, ReplayModeUI
└── Utility/          # Layers
```

**Replay System**: Records vehicle, patrollers, and sensor data during play. Toggle replay mode to play back recorded session with timeline scrubbing. `SimulationMode` singleton manages Play/Replay state, `SimulationRecorder` captures frames in FixedUpdate, `RecordingPlayer` handles interpolated playback. **Important**: Components that track timestamps (cameras, sensors) should check `SimulationMode.Instance.IsReplayMode` internally and use `RecordingPlayer.Instance.PlaybackTime` during replay instead of `Time.time`.

**Entities**: Patrolling NPCs that follow waypoints. `WaypointPatroller` base class with `DronePatroller`, `HumanPatroller`, `CarPatroller` variants. Waypoints are child transforms of a parent object. Features: acceleration/deceleration, corner smoothing, ground snapping (for grounded entities).

**Third-party**: Vehicle physics in `Assets/Ezereal Assets/`, environment in `Assets/Modular Houses/`.

**Excluding an asset from the repository is a compile-time decision, not just a size one.** `NetworkUIController` carried `using ModularHouse;` for a single call to `MaterialChanger` — a type that lives inside the excluded 3.2 GB asset. The project therefore **could not compile from a clean checkout at all**, and that went unnoticed for months because nobody had ever cloned it fresh; it only surfaced when the project was copied without that folder. `DisableMaterialChangers` now matches by type *name* instead, so it works whether or not the asset is present. The same trap applies to `Assets/Ros2ForUnity`: `Ros2Config.Enabled` is false by default, but five scripts declare `using ROS2;`, so the assembly is required to build even when the feature is off. **Before excluding any folder, grep the kept code for its namespace.**

**`Assets/Modular Houses` is NOT in the git repository.** At ~3.2 GB it is 80% of the project and pushes a single commit past GitHub's 2 GiB push limit; it is also only a placeholder for the photogrammetry environments. It is listed in `.gitignore` — re-import it from the Unity Asset Store to open `Simulation.unity` with the full environment. Everything else (scripts, shaders, prefabs, settings, the vehicle assets) is tracked normally.

## Environments

**Lobby + maps.** `Assets/_Project/Scenes/Lobby.unity` owns the whole rig (NetworkManager, Scripts,
Canvas, EventSystem) and is the scene you press Play in. A **map** is any scene under
`Assets/Scenes` other than the lobby; maps are heavy, local-only and **not in git**. The lobby's
environment dropdown lists them automatically (`EnvironmentCatalog`: the folder via AssetDatabase in
the Editor, the build list in a player). Choosing only selects; **Launch** loads the map additively
(`MapLoader`), makes it the active scene, and only then starts Host/Client/Viewer. Every role loads
the map itself.

**Play always starts in the lobby** (`Editor/PlayFromLobby.cs` sets `EditorSceneManager.playModeStartScene`;
toggle under `Tools > Scene > Lobby > Play From Lobby`). Unity otherwise plays the *open* scene - usually a
map, which has no rig, so Play shows nothing at all. Keep the lobby open while testing: Unity reloads
the open editor scenes after Play, and reloading a multi-GB map each time is slow.

Four rules make this work:

- **A map must not carry the rig.** Two `SimulationScheduler`s step physics twice a frame and steal
  the singleton; two NetworkManagers fight over the session. `Tools > Scene > Lobby > 2. Convert Map
  Scenes` switches a map's rig roots off **in place** and prefixes them `[standalone] ` - inactive,
  so none of it ever Awakes. Switch them on to drive the scene standalone again. Not grouped under
  one inactive parent: Netcode forbids a nested NetworkManager, and its "Invalid Nested
  NetworkManager" Auto-Fix moves it back to the root *active* - recreating the duplicate. `MapLoader` refuses a
  map that still has an active rig rather than run with two. `EnvironmentPreparer` step 4 now parks
  instead of copying.
- **The active scene is the map.** Netcode spawns the vehicle into the active scene,
  `VehicleSpawnPoint.Find()` prefers the active scene's point, and lighting comes from it. Spawn
  points belong to maps; `1. Set Up Lobby Scene` removes any from the lobby.
- **Netcode scene management is off** (in the lobby's data and again in code before every start).
  Its client sync looks scenes up by build-list hash, and folder-loaded maps are not in the build
  list. Nothing needs it: there are no in-scene NetworkObjects and every node loads its own map.
- **Start position fields start empty in the lobby** - no map is loaded yet. Empty means the map's
  spawn point; a typed coordinate overrides it once the map is in.

In a build, maps load from the build list until asset-bundle loading exists; `MapLoader.BeginLoad`
is the one place that changes for that. Note that bundles cannot carry scripts - Realscape's map
scripts (`Tile`, `Georeference`, ...) would have to be compiled into the player.

**What travels with a map, not in git:** `Assets/Scenes`, `Assets/Maps`, `_Project/Extracted`,
`RealscapeCore`, `Scenario`, `RealscapeConfiguration`, `UniSimData`, `_Recovered`, `SRP`. Since the original
Forge.ai project was retired, also the models and props its Givat Nili / Taiwan scenes use: `Abrams`,
`Abrams_M1`, `LowPolyBradley`, `LowPoly_M2`, `LowPolySoldier*`, `antenna`, `Road`, `Road gate`,
`ThermalBoxes`, `GPT_Repaired`, `GivatNiliTilesTextures`, `SmartChannel18`, `_Project/Models/{Humans,Drones}`,
`_Project/Prefabs/Entities` (all in `.gitignore`). `Docs/pack_map.ps1` still packs IsfaiaFull only. Verified
that no tracked script, prefab, material or the lobby references anything in them, so a clean clone
compiles. `_Project/Scripts/ThirdParty/RealscapeShims.cs` supplies the `Realscape.Utils` types
(WGS84 <-> ENU geodesy) and `LandcoverClassesDescriptor` that Realscape's scripts use but its
packages do not ship.

### Two editor tools do the whole import

Scenes arrive from Realscape raw and enormous. Run in this order:

1. **`Tools > RenderPipeline > Slim Scene`** (`Editor/SceneSlimmer.cs`) — steps **2 → 4 → 3**, not
   1-2-3-4. Taiwan went 3,805 MB → 437 MB, Isfiya 8,940 MB → 1,151 MB.
2. **`Tools > Scene > Prepare Imported Environment`** (`Editor/EnvironmentPreparer.cs`) — terrain
   layer, colliders, `MaterialTag` per material, rig, spawn point.
3. **`Tools > UI > Add Environment Dropdown (all environment scenes)`** if the catalog changed.

**Run step 4 before step 3.** Asset Serialization is `ForceText`, the imported scenes are binary,
and the first save rewrites them as YAML — which inflates embedded binary data. Extracting
TerrainData first made Taiwan grow from 2,295 MB to 3,862 MB before the textures came out. In the
right order Givat Nili went 146 → 144 → 44 → 10 MB with no spike.

### Traps these tools exist to avoid

- **A `TerrainData` in an .asset cannot reference a scene object.** Moving it out while its
  `TerrainLayer`s are still scene-embedded nulls every layer slot silently — the terrain keeps its
  heightmap, still reports `layers=2`, and loses its textures. Extract layers first.
- **`EditorUtility.CollectDependencies` is not reliable for materials.** On Taiwan it returned 8
  while the renderers held 793. Walk `Renderer.sharedMaterials` directly.
- **Generated asset names must not restart their counter per run.** Unnamed textures save as
  `asset_00000`…; a second pass overwrote the terrain textures the first had written, and the
  terrain rendered fragments of unrelated imagery. Seed the name set from disk.
- **Terrain chunk roots go on the `Terrain` layer, their children must not.** The terrain custom
  pass repaints anything it draws as ground.
- **Spawn points need a search, not one ray down the middle.** The middle of a village is a
  building; on Isfiya the single ray landed on `roof_198`, 5.8 m up. Candidates must be on the
  ground, flat, and clear.
- **Road detection is layered, because no two scenes carry the same evidence.** Givat Nili has
  road-named materials (`Road_MAT`, `Israeli Highway connection MAT`); Givat Nili 2.0 has those
  *and* a 10-layer splatmap whose layers 0/1 are `AsphaltPavedRoad`/`DirtUnpavedRoad`; Taiwan has
  only a `RoadSystem` hierarchy; Isfiya has none of the three and falls back to flat ground. The
  spawn log prints which evidence it found, so a fallback placement is visible rather than silent.
  Road points also **seed** the search: a road is ~6 m wide and the grid steps ~25 m, so a blind
  grid never lands on one. And a road gets a corridor clearance test (12 m fore/aft, 2.5 m to the
  side), not the 6 m all-directions test — every real street has walls or parked cars beside it.
  The spawn point's **rotation** is set along the road, so the vehicle starts pointing down it.
  `Track(n)` roots are terrain chunk groups in all four scenes, never roads — matching that name
  classifies the whole map as road.
- **`Application.CanStreamedLevelBeLoaded` returns false in the Editor** for scenes that are in
  Build Settings and load fine. Walk `SceneUtility.GetScenePathByBuildIndex` instead.

### Missing material assets (the magenta)

Magenta geometry in these scenes is **not** an authored colour and not a shader that failed to
compile — it is a renderer whose material asset is not in the project. The unitypackage exported
from Realscape does not carry every material the scene references; the scene keeps the GUID, Unity
resolves the slot to null, and a null slot draws with the error shader.

`Editor/MissingMaterialRecovery.cs` (`Tools > Scene > Missing Materials`) reports them per scene and
recovers them from another project's `Assets` folder, following each copied material's own GUID
references so its textures come across too. It reads the `.unity` files **as text**, because the
GUID only exists there: once Unity has loaded the scene the broken reference is a plain null and the
GUID is gone.

As surveyed: Givat Nili 2.0 is missing `f182e27…` (13 fence renderers — `Fence t1`, `Construction
Fence`, `FencesTypes`) and `8419234…` (4 more), Taiwan is missing `1bd4577…` across 756 slots, and
Isfiya the same one across 2,536. `899be51…` (CameraTrailNode) is missing in all four.

**This is a sensor-data defect, not a cosmetic one.** `EnvironmentPreparer` assigns `MaterialTag`
per *material*, so a slot with no material cannot be tagged, and untagged geometry falls back to the
sensor material's own values — the ground class. Every magenta surface is currently being exported
as terrain in segmentation, NIR and thermal.

**Known, not caused by the tools:** all three scenes log missing prefabs from the Realscape project
(`Drone`, `InteractiveCamera`, `sophia_hdrp`, `Free Racing Car`, terrain trees). The magenta ribbons
along roads are route markings in the source data.

## Documentation

Update CLAUDE.md and/or README.md only when changes affect:
- Project structure (new folders, moved scripts)
- New systems or architectural patterns
- Build/run process changes
- New third-party dependencies

Skip for: bug fixes, refactors, internal implementation changes, or additions that follow existing patterns.

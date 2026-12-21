# Forge.ai 1.1 — session handoff (2026-12-21)

Paste or attach this file at the start of a new session. The project's own `CLAUDE.md` holds the
long-term architecture; this file is "where we are right now".

## Project
- Unity 6000.3.16f1, HDRP. Project: `C:\Projects\Unity Projects\Forge.ai1.1`.
- GitHub (private): `yanivatReyymark/Forge.ai1.1`, branch `main`, first commit `ca8d1a0`.
- Old projects `Forge.ai` and `Supermarket` are not in use. (`Forge.ai` has a duplicate `Assets/Ros2ForUnity 1` that must be deleted if it is ever opened again.)

## Done in the last session
1. **Lobby + maps.** `Assets/_Project/Scenes/Lobby.unity` owns the rig (NetworkManager, Scripts, Canvas, EventSystem). A map is any scene in `Assets/Scenes`; Launch loads it additively (`MapLoader`). Play always starts in the lobby (`Editor/PlayFromLobby.cs`). Map rigs are switched off in place by `Tools > Scene > Lobby > 2. Convert Map Scenes`. Netcode scene management is off.
2. **Map IsfaiaFull** (from `IsfaiaHDRP_171126.unitypackage`): Slim Scene (15 GB → 141 MB, after fixing SceneSlimmer for compressed textures), Prepare Imported Environment, junk removed. Spawn point placed by hand on the road.
3. **Spawn fix:** `TruckNetworkSetup.PlaceAt` moves the Rigidbody, not just the transform (the vehicle used to fall from (0,0,0), 33 m under the terrain at y = -1000). `SettleOnGround` ray starts 5 km up.
4. **Git:** code + lobby only (~842 MB). Maps and Realscape content are excluded (see `.gitignore`). `Tools > Repository > Report What The Application Uses` lists unused assets. `Docs/pack_map.ps1` zips the map (+ RealscapeCore etc.) for backup or for a recipient.
5. **Compile fixes after the import:** `Scripts/ThirdParty/RealscapeShims.cs` (Realscape.Utils: Vector3d, WGS84<->ENU GeoUtils, verified vs pyproj; LandcoverClassesDescriptor stub); UniSim FPS module behind `#if UNISIM_FPS`; DuckbearLab behind `#if DUCKBEARLAB_UNINET`.
6. **ROS 2 (Ros2ForUnity 1.3.0, Humble, standalone):**
   - Enabled via `Build/Win64/config.json` `{ "physicsFps": 200, "ros2Enabled": 1 }`; `BuildTool` copies it next to the exe.
   - Lobby switch "ROS 2 OUTPUT ON/OFF" (right of "CONNECT AS") → `Ros2Config.SetSessionOverride`.
   - **Fast DDS crashed natively in `rcl_node_init`** (first CreateNode). Workaround that works: Windows user env var `RMW_IMPLEMENTATION=rmw_cyclonedds_cpp`. Only on this PC — another machine or a build would fall back to Fast DDS.
   - `Ros2Trace` writes breadcrumbs to `Logs/ros2_trace.log` (survives native crashes).
   - Published: `/imu/pose` (PoseStamped, NWU frame — not ENU), `/wheel_odom` (custom wheel_msgs). LiDAR still UDP 2368 (not ROS). Cameras have no ROS output.
   - `UI/Ros2Monitor.cs`: **F8** panel (F10 is a Windows menu key — don't use it). Subscriptions are created on the ROS executor thread via `RegisterExecutable` (avoids a native race).
   - `Control/Ros2CmdVelDriver.cs`: drives the vehicle from `/cmd_vel` (Twist): PI speed → throttle/brake, bicycle-model steering, auto gear, 0.5 s watchdog, host only. **Written, not yet compiled/tested.**

## Next steps
1. Compile, then test `/cmd_vel`:
   `ros2 topic pub -r 10 /cmd_vel geometry_msgs/msg/Twist "{linear: {x: 3.0}, angular: {z: 0.2}}"`, or `teleop_twist_keyboard` (hold the key down).
2. Commit + push in GitHub Desktop (uncommitted: BuildTool, config.json, Ros2Monitor, Ros2CmdVelDriver, Ros2Config, Ros2Trace, NetworkUIController ROS switch, pack_map.ps1, .gitignore).
3. Decide whether to make CycloneDDS the project default (not an env var on one PC).
4. Back up the map: run `Docs/pack_map.ps1 -OutFile <another drive>`. The unitypackage is currently the only copy.
5. Later: ArduPilot Rover SITL (JSON backend, UDP 9002) ↔ Forge; Mission Planner over MAVLink. Bypass Ezereal's steering smoothing for autopilot control. Use `Georeference` origin + `GeoUtils` for map alignment.
6. Open questions: LiDAR over ROS 2 (`transmitionProtocol = ROS2_360`)? `/imu/pose` NWU vs ENU?
7. **Reminder Yaniv asked for — ArduPilot disconnect behaviour.** Today, closing SITL counts as a timeout fault: physics pauses until **Resume**, and only then does the keyboard get control back. Option to decide: treat an intentional disconnect (SITL closed) as a clean hand-back to the keyboard with no fault and no Resume, and keep fault+pause only for real faults (gap, malformed packet, conflicting repeat).

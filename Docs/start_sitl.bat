@echo off
rem ============================================================================
rem  Start ArduRover SITL as Forge's physics client, for Mission Planner and/or
rem  QGroundControl - no Mission Planner Simulation tab needed (that tab keeps
rem  forgetting the "json" model).
rem
rem  Order: Forge first (Unity: Play, ARDUPILOT ON, Launch), then run this.
rem
rem  start_sitl.bat          Mission Planner + QGroundControl together
rem                            - Mission Planner: TCP / 127.0.0.1 / 5760 / CONNECT
rem                              (SITL waits for this connection before it boots)
rem                            - QGroundControl: connects by itself (UDP 14550)
rem  start_sitl.bat qgc      QGroundControl only - SITL boots without waiting
rem  ... wipe                factory parameters, mission erased (add to either;
rem                          reload Docs\forge_rover.param and the mission)
rem ============================================================================

set "SITL=%USERPROFILE%\Documents\Mission Planner\sitl"
set "HOME_LOC=32.7114250,35.0760091,428.9,0"

if not exist "%SITL%\ArduRover.exe" (
    echo ArduRover.exe not found in "%SITL%".
    echo Start Rover once from Mission Planner's SIMULATION tab so it downloads the firmware.
    pause
    exit /b 1
)

set "WIPE="
set "QGC_ONLY="
for %%A in (%*) do (
    if /I "%%~A"=="wipe" set "WIPE=-w"
    if /I "%%~A"=="qgc"  set "QGC_ONLY=1"
)

rem SERIAL0 is ArduPilot's first MAVLink port, SERIAL1 the second. Both speak MAVLink,
rem so Mission Planner and QGC can be connected at the same time and see the same vehicle.
if defined QGC_ONLY (
    set "LINKS=--serial0 udpclient:127.0.0.1:14550"
    set "HOWTO=QGroundControl connects by itself on UDP 14550."
) else (
    set "LINKS=--serial0 tcp:0:wait --serial1 udpclient:127.0.0.1:14550"
    set "HOWTO=Mission Planner: TCP / 127.0.0.1 / 5760 / CONNECT  (SITL waits for it).  QGroundControl: connects by itself."
)

rem One SITL at a time: a leftover one would keep the ports and keep talking to Forge.
tasklist /FI "IMAGENAME eq ArduRover.exe" | find /I "ArduRover.exe" >nul
if not errorlevel 1 (
    echo Stopping the ArduRover SITL that is already running...
    taskkill /IM ArduRover.exe /F >nul
    timeout /t 2 /nobreak >nul
)

rem Same working folder Mission Planner uses for the json model, so eeprom.bin
rem (parameters + mission) is shared however SITL was started.
if not exist "%SITL%\json" mkdir "%SITL%\json"
cd /d "%SITL%\json"

echo.
echo ArduRover SITL  -  model json:127.0.0.1  -  home %HOME_LOC%  %WIPE%
echo %HOWTO%
echo Close this window to stop SITL.
echo.
"%SITL%\ArduRover.exe" --model json:127.0.0.1 --speedup 1 --home %HOME_LOC% --defaults "%SITL%\default_params\rover.parm,%~dp0forge_rover.param" -I0 %LINKS% %WIPE%

echo.
echo SITL exited.
pause

@echo off
rem Foxglove Bridge, self-contained: no ROS installation, no Conda, no internet.
rem Shows everything Forge publishes on ROS 2. Leave this window open while you work.
rem In Foxglove: Open connection, Foxglove WebSocket, ws://localhost:8765
rem
rem "Failed to load schemaDefinition for topic /wheel_odom" is expected: that topic uses Forge's own
rem message type. Only that topic is skipped.
setlocal
set "HERE=%~dp0FoxgloveBridge"
if not exist "%HERE%\bin\foxglove_bridge.exe" set "HERE=%~dp0"
if "%HERE:~-1%"=="\" set "HERE=%HERE:~0,-1%"
netstat -ano -p tcp | findstr /c:"127.0.0.1:8765 " | findstr /i "LISTENING" >nul
if not errorlevel 1 (
  echo The bridge is already running in another window, or another program is using port 8765.
  echo Nothing to start: in Foxglove, connect to ws://localhost:8765
  pause
  exit /b 0
)
set "PATH=%HERE%\bin;%SystemRoot%\System32;%SystemRoot%"
set "AMENT_PREFIX_PATH=%HERE%"
set "RMW_IMPLEMENTATION=rmw_fastrtps_cpp"
"%HERE%\bin\foxglove_bridge.exe" --ros-args -p port:=8765 -p address:=127.0.0.1
echo.
echo The bridge has stopped.
pause

@echo off
rem Foxglove Bridge: shows everything Forge publishes on ROS 2 in Foxglove.
rem Leave this window open. In Foxglove: Open connection, Foxglove WebSocket, ws://localhost:8765
rem Forge needs ROS 2 switched on in the lobby.
rem
rem The message "Failed to load schemaDefinition for topic /wheel_odom" is expected: that topic uses
rem Forge's own wheel_msgs type, which the bridge does not have. It skips only that topic.
setlocal
set "ENVDIR=C:\forge_ros"
if not exist "%ENVDIR%\Library\lib\foxglove_bridge\foxglove_bridge.exe" (
  echo Not installed yet - run install_foxglove_bridge.bat first.
  pause
  exit /b 1
)
netstat -ano -p tcp | findstr /c:"127.0.0.1:8765 " | findstr /i "LISTENING" >nul
if not errorlevel 1 (
  echo The bridge is already running in another window, or another program is using port 8765.
  echo Nothing to start: in Foxglove, connect to ws://localhost:8765
  pause
  exit /b 0
)
set "CONDA=%CONDA_EXE%"
if not defined CONDA for %%d in ("C:\Anaconda" "%USERPROFILE%\anaconda3" "%USERPROFILE%\miniconda3" "%USERPROFILE%\miniforge3" "C:\ProgramData\anaconda3" "C:\ProgramData\miniconda3" "C:\ProgramData\miniforge3") do if exist "%%~d\Scripts\conda.exe" if not defined CONDA set "CONDA=%%~d\Scripts\conda.exe"
if not defined CONDA (
  echo Conda was not found. Install Miniforge from https://conda-forge.org/download and run this again.
  pause
  exit /b 1
)
for %%c in ("%CONDA%") do set "ROOT=%%~dpc.."
call "%ROOT%\condabin\conda.bat" activate "%ENVDIR%"
ros2 run foxglove_bridge foxglove_bridge --ros-args -p port:=8765 -p address:=127.0.0.1
pause

@echo off
rem One-time setup of the ROS 2 side for Foxglove: ROS 2 Humble tools and foxglove_bridge, natively on
rem Windows (no WSL), in their own conda environment at C:\forge_ros. About 300 MB to download.
rem Remove it with:  conda env remove -p C:\forge_ros
rem
rem The path must have no spaces: under C:\Users\First Last\ the ros2 command fails with
rem "failed to create process".
setlocal
set "ENVDIR=C:\forge_ros"
set "CONDA=%CONDA_EXE%"
if not defined CONDA for %%d in ("C:\Anaconda" "%USERPROFILE%\anaconda3" "%USERPROFILE%\miniconda3" "%USERPROFILE%\miniforge3" "C:\ProgramData\anaconda3" "C:\ProgramData\miniconda3" "C:\ProgramData\miniforge3") do if exist "%%~d\Scripts\conda.exe" if not defined CONDA set "CONDA=%%~d\Scripts\conda.exe"
if not defined CONDA (
  echo Conda was not found. Install Miniforge from https://conda-forge.org/download and run this again.
  pause
  exit /b 1
)
for %%c in ("%CONDA%") do set "ROOT=%%~dpc.."
if not exist "%ENVDIR%\conda-meta" (
  "%CONDA%" create -y -p "%ENVDIR%" --override-channels -c robostack-humble -c conda-forge ros-humble-ros-base ros-humble-foxglove-bridge
  if errorlevel 1 ( echo Installation failed - see above. & pause & exit /b 1 )
)
rem RoboStack puts these two DLLs in lib, where Windows does not look for them:
rem "foxglove_cpp_shared.dll was not found".
for %%f in (foxglove.dll foxglove_cpp_shared.dll) do if not exist "%ENVDIR%\Library\bin\%%f" copy "%ENVDIR%\Library\lib\%%f" "%ENVDIR%\Library\bin\" >nul
echo.
echo Done. Start the bridge with start_foxglove_bridge.bat
pause

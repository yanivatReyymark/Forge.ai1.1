# Run by VeloView itself at startup (VeloView.exe --script=forge_veloview.py): opens Forge's live LiDAR
# stream with Forge's calibration, so there is no dialog to fill in.
# The calibration file's full path comes in the FORGE_VELOVIEW_CALIBRATION environment variable.
# What happened is written to %TEMP%\forge_veloview.log.
import os
import tempfile
import traceback

_forge_log = os.path.join(tempfile.gettempdir(), "forge_veloview.log")
open(_forge_log, "w").close()


def _forge_say(text):
    with open(_forge_log, "a") as f:
        f.write(str(text) + "\n")


def _forge_open():
    try:
        import lidarview.applogic as lv
        calibration = os.environ.get("FORGE_VELOVIEW_CALIBRATION", "").replace("\\", "/")
        if not os.path.exists(calibration):
            _forge_say("calibration file not found: " + calibration)
            return
        config = lv.getCalibrationConfig()
        config.setCalibrationFile(calibration)
        lv.openSensorStreamWithConfig(config)
        sensor = lv.getSensor()
        used = str(sensor.CalibrationFile)
        _forge_say("stream opened, calibration: " + used)
        # The dialog only knows files already in its list; on a computer where ours was never added it
        # falls back to another one. Setting it on the stream itself works either way.
        if os.path.normcase(os.path.normpath(used)) != os.path.normcase(os.path.normpath(calibration)):
            sensor.CalibrationFile = calibration
            sensor.UpdatePipelineInformation()
            _forge_say("calibration set to: " + str(sensor.CalibrationFile))
        lv.updateUIwithNewLidar()
        from PythonQt import QtCore
        QtCore.QTimer.singleShot(3000, _forge_settle)
    except Exception:
        _forge_say(traceback.format_exc())


def _forge_settle():
    # Opening a stream from a script makes Qt print two harmless "Cannot queue arguments" notices, and
    # VeloView pops up its message window for them. Close it.
    try:
        from PythonQt import QtGui
        for widget in QtGui.QApplication.allWidgets():
            if widget.windowTitle == "Output Messages" and widget.visible:
                widget.hide()
                _forge_say("message window hidden")
        # The stream's own word on what it receives: with Forge's calibration -19.8 to +19.8 degrees.
        import lidarview.applogic as lv
        points = lv.getSensor().GetClientSideObject().GetOutputDataObject(0)
        angles = points.GetPointData().GetArray("vertical_angle") if points else None
        if angles:
            _forge_say("receiving %d points, vertical angles %.2f to %.2f" % ((points.GetNumberOfPoints(),) + angles.GetRange()))
        else:
            _forge_say("no points yet - press LAUNCH SIMULATION in Forge")
    except Exception:
        _forge_say(traceback.format_exc())


def _forge_wait(tries=120):
    # This script runs early: VeloView registers its dialogs and loads lidarview.applogic only later, and
    # importing that module before then fails. So look for it without importing it, until it is up.
    import sys
    from PythonQt import QtCore
    if hasattr(sys.modules.get("lidarview.applogic"), "app"):
        QtCore.QTimer.singleShot(500, _forge_open)
    elif tries > 0:
        QtCore.QTimer.singleShot(500, lambda: _forge_wait(tries - 1))
    else:
        _forge_say("VeloView did not finish starting")


try:
    _forge_wait()
except Exception:
    _forge_say(traceback.format_exc())

"""Builds Build/FoxgloveBridge: foxglove_bridge as a self-contained folder for the user package.

Takes it out of the conda environment made by install_foxglove_bridge.bat and keeps only what the
bridge loads - the exe, its DLL closure, the message packages and their type support, and the index
that ROS 2 finds them by. ~110 MB, no Conda, Python, ROS installation or internet needed to run it.

Run again only when the environment is updated:
    pip install pefile
    python make_foxglove_bridge.py [environment, default C:/forge_ros]
"""
import json
import os
import shutil
import sys

import pefile

ENV = sys.argv[1] if len(sys.argv) > 1 else "C:/forge_ros"
LIB = os.path.join(ENV, "Library")
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "Build", "FoxgloveBridge")

MESSAGES = """action_msgs actionlib_msgs builtin_interfaces composition_interfaces diagnostic_msgs
geometry_msgs lifecycle_msgs nav_msgs rcl_interfaces rmw_dds_common rosgraph_msgs sensor_msgs shape_msgs
statistics_msgs std_msgs std_srvs stereo_msgs tf2_msgs trajectory_msgs unique_identifier_msgs
visualization_msgs""".split()
OTHERS = "foxglove_bridge rmw_fastrtps_cpp rmw_fastrtps_shared_cpp rmw_implementation rclcpp rcl".split()
# Loaded by name at run time, so no import table mentions them.
BY_NAME = {"rmw_fastrtps_cpp.dll", "rmw_implementation.dll", "rcl_logging_spdlog.dll", "foxglove_bridge_component.dll"}
INDEX = """packages rosidl_interfaces rmw_typesupport rmw_typesupport_c rmw_typesupport_cpp
rmw_output_patterns""".split()

dlls = {}
for folder in (ENV, os.path.join(LIB, "bin")):
    for name in os.listdir(folder):
        if name.lower().endswith(".dll"):
            dlls.setdefault(name.lower(), os.path.join(folder, name))


def imports(path):
    pe = pefile.PE(path, fast_load=True)
    pe.parse_data_directories(directories=[1, 13])
    found = getattr(pe, "DIRECTORY_ENTRY_IMPORT", []) + getattr(pe, "DIRECTORY_ENTRY_DELAY_IMPORT", [])
    return [e.dll.decode().lower() for e in found]


todo = [os.path.join(LIB, "lib", "foxglove_bridge", "foxglove_bridge.exe")]
todo += [p for n, p in dlls.items()
         if n in BY_NAME or (any(n.startswith(m + "__") for m in MESSAGES) and "_py" not in n)]
needed = set()
while todo:
    path = todo.pop()
    if path not in needed:
        needed.add(path)
        todo += [dlls[d] for d in imports(path) if d in dlls]

shutil.rmtree(OUT, ignore_errors=True)
copied = []


def put(source, target):
    target = os.path.join(OUT, target)
    os.makedirs(os.path.dirname(target), exist_ok=True)
    shutil.copyfile(source, target)
    copied.append(source)


for path in needed:
    name = os.path.basename(path)
    if not name.startswith("api-ms"):        # part of Windows 10 and later
        put(path, os.path.join("bin", name))

for package in MESSAGES + OTHERS:
    base = os.path.join(LIB, "share", package)
    for folder, _, files in os.walk(base):
        inside = os.path.relpath(folder, base)
        if inside.split(os.sep)[0] in ("cmake", "environment", "rust", "hook"):
            continue
        for f in files:
            if f.endswith((".msg", ".srv", ".action", ".xml")):
                put(os.path.join(folder, f), os.path.normpath(os.path.join("share", package, inside, f)))
    for kind in INDEX:
        entry = os.path.join("share", "ament_index", "resource_index", kind, package)
        if os.path.exists(os.path.join(LIB, entry)):
            put(os.path.join(LIB, entry), entry)
for kind in ("rosidl_typesupport_c", "rosidl_typesupport_cpp"):
    folder = os.path.join("share", "ament_index", "resource_index", kind)
    for f in os.listdir(os.path.join(LIB, folder)):
        put(os.path.join(LIB, folder, f), os.path.join(folder, f))

# Whose files these are, from conda's own records.
owner = {}
for f in os.listdir(os.path.join(ENV, "conda-meta")):
    if f.endswith(".json"):
        with open(os.path.join(ENV, "conda-meta", f), encoding="utf-8") as fh:
            m = json.load(fh)
        for item in m.get("files", []):
            owner[item.replace("\\", "/").lower()] = (m["name"], m["version"], m.get("license") or "see package")
used = sorted({owner[k] for k in (os.path.relpath(c, ENV).replace("\\", "/").lower() for c in copied) if k in owner})
with open(os.path.join(OUT, "LICENSES.txt"), "w", encoding="ascii", errors="replace", newline="\r\n") as fh:
    fh.write("Packages this folder is made of (binaries from RoboStack and conda-forge, unmodified)\n\n")
    for name, version, licence in used:
        fh.write(f"{name:<42}{version:<16}{licence}\n")
    fh.write("\nSources: https://github.com/foxglove/foxglove-sdk  https://github.com/ros2  "
             "https://github.com/RoboStack/ros-humble  https://conda-forge.org\n")

shutil.copyfile(os.path.join(HERE, "package_foxglove_bridge.bat"), os.path.join(OUT, "Start Foxglove Bridge.bat"))
print(f"{len(copied)} files, {sum(os.path.getsize(c) for c in copied) / 1e6:.0f} MB, {len(used)} packages -> {os.path.normpath(OUT)}")

#!/usr/bin/env python3
"""Capture the PAL4 title menu through Remote Control.

Boots the editor, starts PIE, selects PAL4 in GameHost, waits for the menu and
execs HighResShot through UPal3AssetHelper.TakeScreenshot. The resulting PNG is
copied to Saved/Review/Pal4MenuShot-<time>/Pal4Menu.png.
"""
import json
import os
import signal
import socket
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
EDITOR = os.environ.get("UE_EDITOR", "/Users/admin/Documents/Code/UE5.9/Engine/Binaries/Mac/UnrealEditor")
UPROJECT = ROOT / "SharpDemo.uproject"
DATA = os.environ.get(
    "PAL4_DATA_PATH",
    "/Volumes/Samsung/Program Files (x86)/Steam/steamapps/common/Chinese Paladin 4",
)
OUT = ROOT / "Saved/Review" / ("Pal4MenuShot-" + time.strftime("%Y%m%d-%H%M%S"))
OUT.mkdir(parents=True, exist_ok=True)
LOG = OUT / "Editor.log"

with socket.socket() as listener:
    listener.bind(("127.0.0.1", 0))
    PORT = listener.getsockname()[1]

BASE = f"http://127.0.0.1:{PORT}"
NATIVE = "/Script/SharpDemo.Default__Pal3DebugOverlay"
ASSETS = "/Script/SharpDemo.Default__Pal3AssetHelper"

command_line = [
    EDITOR,
    str(UPROJECT),
    "-unattended",
    "-nosplash",
    "-nosound",
    "-windowed",
    "-ResX=1920",
    "-ResY=1080",
    "-ini:RemoteControl:[/Script/RemoteControlCommon.RemoteControlSettings]:RemoteControlHttpServerPort=" + str(PORT),
    "-ExecCmds=WebControl.StartServer",
    "-abslog=" + str(LOG),
]
env = os.environ.copy()
env["PAL4_DATA_PATH"] = DATA
stream = (OUT / "stdout.log").open("w")
process = subprocess.Popen(command_line, cwd=ROOT, env=env, stdout=stream,
                           stderr=subprocess.STDOUT, start_new_session=True)


def log_text():
    return LOG.read_text(errors="replace") if LOG.exists() else ""


def call(path, function, parameters=None):
    request = urllib.request.Request(
        BASE + "/remote/object/call",
        data=json.dumps({"objectPath": path, "functionName": function,
                         "parameters": parameters or {}}).encode(),
        headers={"Content-Type": "application/json"},
        method="PUT",
    )
    with urllib.request.urlopen(request, timeout=30) as response:
        return json.load(response)


def wait(condition, label, seconds=300):
    deadline = time.monotonic() + seconds
    last = ""
    while time.monotonic() < deadline:
        if process.poll() is not None:
            raise RuntimeError("editor exited during " + label)
        if "Fatal error:" in log_text():
            raise RuntimeError("fatal error during " + label)
        try:
            value = condition()
            if value:
                return value
        except Exception as error:  # RC not ready yet
            last = str(error)
        time.sleep(1)
    raise TimeoutError(label + ": " + last)


def command(host, name, argument=""):
    result = call(host, "ExecuteGameCommand", {"command": name, "argument": argument})
    return json.loads(result["ReturnValue"])


def find_host():
    paths = call(NATIVE, "FindActorPaths", {"NameContains": "GameHostDriver", "MaxCount": 2})["ReturnValue"]
    return next((line.split(" |")[0] for line in paths.splitlines() if "PersistentLevel" in line), None)


try:
    wait(lambda: "Engine is initialized." in log_text(), "editor initialization", 360)
    call(NATIVE, "StartPieSession")
    host = wait(find_host, "game host", 180)
    wait(lambda: command(host, "host-ui")["result"]["visible"], "game menu", 180)
    command(host, "host-click", "host_game:pal4")
    command(host, "host-click", "host_start")
    wait(lambda: command(host, "host-status")["running"], "PAL4 session", 180)
    # Give the title menu, atlas upload, ZJM world and overlay a few frames.
    time.sleep(10)
    call(ASSETS, "TakeScreenshotUI", {"Width": 2560, "Height": 1440})
    screenshots = ROOT / "Saved/Screenshots"

    def latest_shot():
        started = time.time() - 30
        candidates = sorted(
            (path for path in screenshots.rglob("*.png") if path.stat().st_mtime >= started
             and "Pal4MenuShot" not in str(path)),
            key=lambda path: path.stat().st_mtime)
        return candidates[-1] if candidates else None

    shot = wait(latest_shot, "screenshot", 120)
    target = OUT / "Pal4Menu.png"
    target.write_bytes(shot.read_bytes())
    print("SHOT=" + str(target))
finally:
    if process.poll() is None:
        try:
            os.killpg(process.pid, signal.SIGTERM)
        except ProcessLookupError:
            pass
        try:
            process.wait(timeout=20)
        except subprocess.TimeoutExpired:
            try:
                os.killpg(process.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
    stream.close()

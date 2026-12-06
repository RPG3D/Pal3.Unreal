#!/usr/bin/env python3
"""Verify the free-follow camera's occlusion easing and minimum distance.

Starts at 柳府 (M04/1), stands next to the wall behind the spawn point, and
samples `status` while turning into and out of the occluder. Scripted camera
shots are not touched by this path.
"""
import json
import os
import re
import socket
import subprocess
import sys
import time
import urllib.request
from pathlib import Path
from pal4_verify import connect_or_launch, require_ok, write_result

ROOT = Path(__file__).resolve().parents[2]
EDITOR = os.environ.get(
    "UE_EDITOR", "D:/Code/UE5/Engine/Binaries/Win64/UnrealEditor.exe")
UPROJECT = ROOT / "SharpDemo.uproject"
DATA = os.environ.get(
    "PAL4_DATA_PATH",
    "E:/Program Files (x86)/Steam/steamapps/common/Chinese Paladin 4",
)
OUT = ROOT / "Saved/Review" / ("Pal4CameraCollision-" + time.strftime("%Y%m%d-%H%M%S"))
OUT.mkdir(parents=True, exist_ok=True)
LOG = OUT / "Editor.log"

with socket.socket() as listener:
    listener.bind(("127.0.0.1", 0))
    PORT = listener.getsockname()[1]

BASE = f"http://127.0.0.1:{PORT}"
NATIVE = "/Script/SharpDemo.Default__Pal3DebugOverlay"
ASSETS = "/Script/SharpDemo.Default__Pal3AssetHelper"

command_line = [
    EDITOR, str(UPROJECT), "-unattended", "-nosplash", "-windowed",
    "-ResX=1280", "-ResY=720",
    "-ini:RemoteControl:[/Script/RemoteControlCommon.RemoteControlSettings]:RemoteControlHttpServerPort=" + str(PORT),
    "-ExecCmds=WebControl.StartServer",
    "-abslog=" + str(LOG),
]
env = os.environ.copy()
env["PAL4_DATA_PATH"] = DATA

BASE, process, LOG = connect_or_launch(ROOT, PORT, command_line, env, LOG)
checks = []


def log_text():
    return LOG.read_text(errors="replace") if LOG.exists() else ""


def call(path, function, parameters=None):
    request = urllib.request.Request(
        BASE + "/remote/object/call",
        data=json.dumps({"objectPath": path, "functionName": function,
                         "parameters": parameters or {}}).encode(),
        headers={"Content-Type": "application/json"}, method="PUT")
    with urllib.request.urlopen(request, timeout=60) as response:
        return json.load(response)


def wait(condition, label, seconds=120):
    deadline = time.monotonic() + seconds
    last = ""
    while time.monotonic() < deadline:
        if process is not None and process.poll() is not None:
            raise RuntimeError("editor exited during " + label)
        try:
            value = condition()
            if value:
                return value
        except Exception as error:
            last = str(error)
        time.sleep(0.5)
    raise TimeoutError(label + ": " + last)


def find_host():
    paths = call(NATIVE, "FindActorPaths",
                 {"NameContains": "GameHostDriver", "MaxCount": 2})["ReturnValue"]
    return next((line.split(" |")[0] for line in paths.splitlines()
                 if "PersistentLevel" in line), None)


def host_command(host, name, argument=""):
    return call(host, "ExecuteGameCommand",
                {"command": name, "argument": argument}).get("ReturnValue")


def checked(host, name, argument=""):
    value = host_command(host, name, argument)
    require_ok(value, name + " " + argument)
    checks.append({"command": name, "argument": argument, "result": value})
    return value


def status(host):
    return host_command(host, "status") or ""


def distance(text):
    match = re.search(r"cameraDist=(-?[0-9.]+)", text)
    assert match, "cameraDist missing: " + text
    return float(match.group(1))


def sample(host, label):
    text = status(host)
    value = distance(text)
    checks.append({label: text})
    print(label, "cameraDist=", value)
    return value


def screenshot(tag):
    call(ASSETS, "TakeScreenshotUI", {"Width": 1280, "Height": 720})
    time.sleep(2)
    shots = sorted((p for p in (ROOT / "Saved/Screenshots").rglob("*.png")
                    if p.stat().st_mtime >= time.time() - 12),
                   key=lambda p: p.stat().st_mtime)
    if shots:
        target = OUT / (tag + ".png")
        target.write_bytes(shots[-1].read_bytes())
        print("shot:", target)
        checks.append({"screenshot": str(target)})
    else:
        print("shot missing:", tag)


try:
    wait(lambda: "Engine is initialized." in log_text(), "editor initialization", 360)
    call(NATIVE, "StartPieSession")
    host = wait(find_host, "game host", 180)
    wait(lambda: json.loads(host_command(host, "host-ui"))["result"]["visible"],
         "game menu", 120)
    host_command(host, "host-click", "host_game:pal4")
    host_command(host, "host-click", "host_start")
    wait(lambda: json.loads(host_command(host, "host-status"))["running"],
         "PAL4 session", 120)
    time.sleep(6)

    print("story:", checked(host, "start-story", "qingluan-after-opening"))
    wait(lambda: "canWalk=True" in status(host), "cave ready", 180)
    time.sleep(1)

    # The M01/1 cave has a wall ~46 units behind save-001's position at
    # angle 240. Facing angle 60 puts the follow boom into that wall.
    checked(host, "warp", "490.2,41.7,392.8")
    checked(host, "set-angle", "60")
    time.sleep(0.3)
    early = sample(host, "occluded-early")
    time.sleep(2.0)
    occluded = sample(host, "occluded-settled")
    screenshot("01-occluded-near-wall")
    assert occluded >= 150.0, f"minimum follow distance violated: {occluded}"
    assert early > occluded + 3.0, f"occlusion snapped instead of easing: {early}->{occluded}"

    # Turning in this low cave still hits the ceiling, so the boom stays near
    # the minimum; extension is covered by the state-machine unit tests.
    checked(host, "set-angle", "240")
    time.sleep(0.6)
    turned = sample(host, "turned-away")
    screenshot("02-turned")
    assert turned >= 150.0, f"boom dipped below the minimum: {turned}"

    state = status(host)
    assert "canWalk=True" in state and "faults=0" in state and "aborts=0" in state, state
    print("final:", state)
finally:
    write_result(OUT, sys.exc_info()[1], checks)
    try:
        call(NATIVE, "StopPieSession")
    except Exception:
        pass
    if process is not None and process.poll() is None:
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)],
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    print("out:", OUT)

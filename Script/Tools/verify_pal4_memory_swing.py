#!/usr/bin/env python3
"""Verify the father-memory sword swing animates when the player is far away.

The memory camera frames MN004 (model 236J01, idle J01) while the player can
still be at the cave entrance. The free-follow LOD uses the player as its
origin, so this check warps the player far outside the mid LOD ring before
re-entering Q01/Q01 with story global 10601 and captures the "喝！——喝！——喝！"
frame.
"""
import json
import os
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
OUT = ROOT / "Saved/Review" / ("Pal4MemorySwing-" + time.strftime("%Y%m%d-%H%M%S"))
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
        if "Fatal error:" in log_text():
            raise RuntimeError("fatal error during " + label)
        try:
            value = condition()
            if value:
                return value
        except Exception as error:
            last = str(error)
        time.sleep(1)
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


def load_state(host):
    return host_command(host, "load-state") or ""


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

    checked(host, "start-story", "save-003")
    wait(lambda: "M01/3" in log_text(), "cave entry", 180)
    wait(lambda: "worldLoad=False" in load_state(host) and "screen=False" in load_state(host),
         "cave world", 180)
    time.sleep(2)

    # Reproduce the tablet case: the memory cutscene is far from the player,
    # so the free-follow view cone cannot be responsible for animating MN004.
    checked(host, "warp", "2500,0,2500")
    time.sleep(0.5)
    checked(host, "global", "0=10601")
    checked(host, "scene", "Q01/Q01")
    wait(lambda: "cg=11" in load_state(host), "old-TV CG effect", 180)
    wait(lambda: "喝！——喝！——喝！" in log_text(), "sword-practice line", 180)
    screenshot("01-father-memory-swing")
    time.sleep(1)
    screenshot("02-father-memory-swing-later")

    log = log_text()
    assert "[game] CG effect 11 (old-tv)" in log, "giCGEffPlay(11) missing"
    assert "[game] npc do action 'MN003' 'J01'" in log, "MN003/J01 action missing"
    assert "[pal4] actor 236J01 animation J01" in log, \
        "visible MN004/J01 never sampled after cutscene camera started"
    checks.append({"mn004-j01": "sampled in script camera"})

    state = load_state(host)
    status_text = host_command(host, "status") or ""
    assert "faults=0" in status_text and "aborts=0" in status_text, "VM fault/abort: " + status_text
    assert "cg=11" in state, "CG effect cleared too early: " + state
    checks.append({"status": status_text})
    print("--- memory lines ---")
    for line in log.splitlines():
        if any(token in line for token in (
                "CG effect", "camera run '002'", "npc do action 'MN003'",
                "actor 236J01 animation", "喝！——喝！——喝！")):
            print(line)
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

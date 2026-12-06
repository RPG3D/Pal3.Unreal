#!/usr/bin/env python3
"""Verify PAL4 2D sound and EFT Sound3DObject playback in PIE.

The check is log-based: the runtime audio helper prints one line per decoded
sample and the managed sound bridge prints the requested name/handle. It also
plays a Prt_Strip effect and captures a screenshot for visual review.
"""
import json
import os
import socket
import subprocess
import sys
import time
import urllib.request
from pathlib import Path
from pal4_verify import connect_or_launch, require_ok, require_healthy, write_result

ROOT = Path(__file__).resolve().parents[2]
EDITOR = os.environ.get(
    "UE_EDITOR", "D:/Code/UE5/Engine/Binaries/Win64/UnrealEditor.exe")
UPROJECT = ROOT / "SharpDemo.uproject"
DATA = os.environ.get(
    "PAL4_DATA_PATH",
    "E:/Program Files (x86)/Steam/steamapps/common/Chinese Paladin 4",
)
OUT = ROOT / "Saved/Review" / ("Pal4Sound-" + time.strftime("%Y%m%d-%H%M%S"))
OUT.mkdir(parents=True, exist_ok=True)
LOG = OUT / "Editor.log"

with socket.socket() as listener:
    listener.bind(("127.0.0.1", 0))
    PORT = listener.getsockname()[1]

BASE = f"http://127.0.0.1:{PORT}"
NATIVE = "/Script/SharpDemo.Default__Pal3DebugOverlay"
ASSETS = "/Script/SharpDemo.Default__Pal3AssetHelper"

# No -nosound: SpawnSound2D must create a real component for the helper to
# report a handle. The test asserts the decode/play path, not speaker volume.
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


def status(host):
    try:
        return host_command(host, "status") or ""
    except Exception:
        return ""


def screenshot(tag):
    call(ASSETS, "TakeScreenshot", {"Width": 1280, "Height": 720})
    time.sleep(2)
    shots = sorted((p for p in (ROOT / "Saved/Screenshots").rglob("*.png")
                    if p.stat().st_mtime >= time.time() - 12),
                   key=lambda p: p.stat().st_mtime)
    if shots:
        target = OUT / (tag + ".png")
        target.write_bytes(shots[-1].read_bytes())
        print("shot:", target)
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

    print("story:", checked(host, "start-story", "liu-residence"))
    wait(lambda: all(t in (host_command(host, "load-state") or "")
                     for t in ("canWalk=True", "worldLoad=False", "screen=False")),
         "liu residence ready", 180)
    time.sleep(2)

    # gi2DSoundPlay current slot: mode 1 returns -1 and starts WJ001.wav.
    print("sound WJ001:", checked(host, "sound", "WJ001,1"))
    wait(lambda: "[pal4] sfx 'WJ001' mode=1" in log_text(), "WJ001 playback", 30)
    # Detached slot: mode -1 returns an ID for gi2DSoundStopID.
    print("sound WA01:", checked(host, "sound", "WA01,-1"))
    wait(lambda: "[pal4] sfx 'WA01' mode=-1 id=0" in log_text(), "WA01 playback", 30)
    stats = host_command(host, "sound-stats")
    checks.append({"sound-stats": stats})
    print("sound stats:", stats)
    assert "played=" in stats, "Missing sound statistics"
    played = int(stats.split("played=")[1].split()[0])
    assert played >= 2, "Expected two managed sound requests, got " + stats
    checked(host, "sound-stop")
    checked(host, "sound-stopid", "0")

    # EFT Sound3DObject: H_081 plays WE050.wav once at time zero, H_112 loops
    # WE066.wav through PlaySound3DTask Loop=1.
    print("effect H_081:", checked(host, "effect", "H_081"))
    wait(lambda: "[pal4] effect sound 'WE050.wav'" in log_text(), "H_081 sound", 30)
    print("effect H_112:", checked(host, "effect", "H_112"))
    wait(lambda: "[pal4] effect sound 'WE066.wav'" in log_text(), "H_112 sound", 30)
    stats = host_command(host, "sound-stats")
    checks.append({"sound-stats-after-effects": stats})
    print("sound stats after effects:", stats)

    # Prt_Strip effect: Y_004 renders a particle ribbon; capture it for review.
    print("effect Y_004:", checked(host, "effect", "Y_004"))
    wait(lambda: any(i["name"] == "Y_004"
                     for i in json.loads(host_command(host, "effects-state"))["instances"]),
         "Y_004 instance", 30)
    time.sleep(1.5)
    screenshot("01-strip-y004")

    log = log_text()
    assert "could not start" not in log, "A sound failed to start"
    assert "decode failed" not in log, "The WAV decoder rejected a sample"
    assert "degenerate triangles" not in log, "A strip mesh emitted degenerate triangles"
    require_healthy(status(host), host_command(host, "load-state"))
    print("--- sound log ---")
    for line in log.splitlines():
        if "[pal4] sfx" in line or "[pal4] effect sound" in line or "[Pal3Audio]" in line:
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

#!/usr/bin/env python3
"""Verify the Chaohu fallen-trunk jump works in both directions."""
import json
import os
import re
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
OUT = ROOT / "Saved/Review" / ("Pal4Jump-" + time.strftime("%Y%m%d-%H%M%S"))
OUT.mkdir(parents=True, exist_ok=True)
LOG = OUT / "Editor.log"

with socket.socket() as listener:
    listener.bind(("127.0.0.1", 0))
    PORT = listener.getsockname()[1]
BASE = f"http://127.0.0.1:{PORT}"
NATIVE = "/Script/SharpDemo.Default__Pal3DebugOverlay"
ASSETS = "/Script/SharpDemo.Default__Pal3AssetHelper"

BASE, process, LOG = connect_or_launch(ROOT, PORT, [
    EDITOR, str(UPROJECT), "-unattended", "-nosplash", "-nosound", "-windowed",
    "-ResX=1920", "-ResY=1080",
    "-ini:RemoteControl:[/Script/RemoteControlCommon.RemoteControlSettings]:RemoteControlHttpServerPort=" + str(PORT),
    "-ExecCmds=WebControl.StartServer", "-abslog=" + str(LOG),
], {**os.environ, "PAL4_DATA_PATH": DATA}, LOG)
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


def wait(condition, label, seconds=180):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        if process is not None and process.poll() is not None:
            raise RuntimeError("editor exited during " + label)
        try:
            value = condition()
            if value:
                return value
        except Exception:
            pass
        time.sleep(1)
    raise TimeoutError(label)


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


def position(host):
    match = re.search(r"location=X=([-0-9.]+) Y=([-0-9.]+) Z=([-0-9.]+)", status(host))
    return tuple(float(v) for v in match.groups()) if match else None


def screenshot(tag):
    call(ASSETS, "TakeScreenshot", {"Width": 1280, "Height": 720})
    time.sleep(1.5)
    shots = sorted((p for p in (ROOT / "Saved/Screenshots").rglob("*.png")
                    if p.stat().st_mtime >= time.time() - 10),
                   key=lambda p: p.stat().st_mtime)
    if shots:
        (OUT / (tag + ".png")).write_bytes(shots[-1].read_bytes())
        print("shot:", OUT / (tag + ".png"))


try:
    wait(lambda: "Engine is initialized." in log_text(), "editor", 360)
    call(NATIVE, "StartPieSession")
    paths = wait(lambda: call(NATIVE, "FindActorPaths",
                              {"NameContains": "GameHostDriver", "MaxCount": 2})["ReturnValue"],
                 "host")
    host = next(line.split(" |")[0] for line in paths.splitlines()
                if "PersistentLevel" in line)
    wait(lambda: json.loads(host_command(host, "host-ui"))["result"]["visible"], "launcher")
    host_command(host, "host-click", "host_game:pal4")
    host_command(host, "host-click", "host_start")
    wait(lambda: json.loads(host_command(host, "host-status"))["running"], "pal4")
    time.sleep(6)
    print("story:", checked(host, "start-story", "chaohu-entry"))
    wait(lambda: all(t in (host_command(host, "load-state") or "") for t in ("canWalk=True", "worldLoad=False", "screen=False")), "chaohu")
    print("warp:", checked(host, "warp", "2530,-197,1198"))
    checked(host, "set-angle", "90")
    time.sleep(1)
    before = position(host)
    print("start:", before)
    print("jump-info A:", host_command(host, "jump-info"))
    print("jump A:", checked(host, "jump"))
    time.sleep(1.6)
    after_a = position(host)
    print("after A:", after_a)
    screenshot("01-after-forward")
    checked(host, "set-angle", "270")
    time.sleep(0.8)
    print("jump-info B:", host_command(host, "jump-info"))
    print("jump B:", checked(host, "jump"))
    time.sleep(1.6)
    after_b = position(host)
    print("after B:", after_b)
    screenshot("02-after-back")
    start = before
    if start is None or after_a is None or after_b is None:
        raise AssertionError("Missing player coordinates")
    forward = tuple(a - b for a, b in zip(after_a, start))
    backward = tuple(a - b for a, b in zip(after_b, after_a))
    if sum(v*v for v in forward) < 40**2 or sum(v*v for v in backward) < 40**2:
        raise AssertionError("Jump did not move the player in both directions")
    if sum(a*b for a,b in zip(forward, backward)) >= 0:
        raise AssertionError("Return jump did not reverse direction")
    if sum((a-b)**2 for a,b in zip(after_b, start)) > 150**2:
        raise AssertionError("Return jump did not land near the starting side")
    require_healthy(status(host), host_command(host, "load-state"))
    checks.append({"start": start, "forward": after_a, "back": after_b})
    print("PASS forward", after_a, "back", after_b)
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

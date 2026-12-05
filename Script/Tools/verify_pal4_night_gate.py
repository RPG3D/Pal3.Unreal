#!/usr/bin/env python3
"""Verify 柳府 night grade, rotating gate ring and the post-teleport stick."""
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
OUT = ROOT / "Saved/Review" / ("Pal4NightGate-" + time.strftime("%Y%m%d-%H%M%S"))
OUT.mkdir(parents=True, exist_ok=True)
LOG = OUT / "Editor.log"

with socket.socket() as listener:
    listener.bind(("127.0.0.1", 0))
    PORT = listener.getsockname()[1]
BASE = f"http://127.0.0.1:{PORT}"
NATIVE = "/Script/SharpDemo.Default__Pal3DebugOverlay"
ASSETS = "/Script/SharpDemo.Default__Pal3AssetHelper"

env = {**os.environ, "PAL4_DATA_PATH": DATA, "PAL4_TOUCH_STICK": "1"}
BASE, process, LOG = connect_or_launch(ROOT, PORT, [
    EDITOR, str(UPROJECT), "-unattended", "-nosplash", "-nosound", "-windowed",
    "-ResX=1920", "-ResY=1080",
    "-ini:RemoteControl:[/Script/RemoteControlCommon.RemoteControlSettings]:RemoteControlHttpServerPort=" + str(PORT),
    "-ExecCmds=WebControl.StartServer", "-abslog=" + str(LOG),
], env, LOG)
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
    if name == "night":
        expected = "night" if argument == "on" else "day"
        if value != expected:
            raise AssertionError(f"{name} {argument}: expected {expected}, got {value!r}")
    else:
        require_ok(value, name + " " + argument)
    checks.append({"command": name, "argument": argument, "result": value})
    return value


def load_state(host):
    return host_command(host, "load-state") or ""


def screenshot(tag):
    call(ASSETS, "TakeScreenshot", {"Width": 1280, "Height": 720})
    time.sleep(1.6)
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
    print("story:", checked(host, "start-story", "liu-residence"))
    wait(lambda: all(t in load_state(host) for t in ("canWalk=True", "worldLoad=False", "screen=False")), "liu residence")
    time.sleep(2)
    print("day state:", load_state(host))
    screenshot("01-day")

    print("night on:", checked(host, "night", "on"))
    time.sleep(1)
    assert "night=True" in load_state(host), "Night state did not apply"
    print("night state:", load_state(host))
    screenshot("02-night")

    # The original burst hides after its short task track. Sample while it
    # is alive; waiting a second would only compare two empty screenshots.
    print("effect H_121:", checked(host, "effect", "H_121"))
    time.sleep(0.05)
    ring_a = host_command(host, "effects-detail", "H_121")
    time.sleep(0.10)
    ring_b = host_command(host, "effects-detail", "H_121")
    assert ring_a and ring_a != "none" and ring_b != ring_a, "Teleport mesh did not animate"
    checks.append({"ringAnimated": True})
    screenshot("03-ring-a")
    time.sleep(1.2)
    screenshot("03-ring-b")

    print("night off:", checked(host, "night", "off"))
    time.sleep(0.5)
    assert "night=False" in load_state(host), "Day state did not restore"
    screenshot("04-day-restored")

    # The story gate itself sets state 1 (night) via giSetTempGameState.
    print("func7001:", checked(host, "script-fn", "func7001"))
    time.sleep(2.5)
    assert "night=True" in load_state(host), "Gate script did not enable night"
    print("auto night:", load_state(host))
    screenshot("05-auto-night")

    # Gate function: lock -> effect -> teleport -> flash -> H_122 -> unlock.
    print("func7003:", checked(host, "script-fn", "func7003"))
    time.sleep(6)
    wait(lambda: all(t in load_state(host) for t in ("canWalk=True", "screen=False")), "gate unlock")
    state = load_state(host)
    require_healthy(host_command(host, "status"), state)
    assert "stick=True" in state, "Movement stick did not recover after teleport"
    checks.append({"afterGate": state})
    print("after gate:", state)
    print("status:", host_command(host, "status"))
    screenshot("05-after-gate")

    print("--- log tail ---")
    for line in log_text().splitlines()[-40:]:
        if "effect" in line or "player" in line or "temp game" in line:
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

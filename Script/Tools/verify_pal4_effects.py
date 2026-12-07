#!/usr/bin/env python3
"""Verify PAL4 Effect.cpk rendering in PIE: cave motes and the Liu mansion ring."""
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
OUT = ROOT / "Saved/Review" / ("Pal4Effects-" + time.strftime("%Y%m%d-%H%M%S"))
OUT.mkdir(parents=True, exist_ok=True)
LOG = OUT / "Editor.log"

with socket.socket() as listener:
    listener.bind(("127.0.0.1", 0))
    PORT = listener.getsockname()[1]

BASE = f"http://127.0.0.1:{PORT}"
NATIVE = "/Script/SharpDemo.Default__Pal3DebugOverlay"
ASSETS = "/Script/SharpDemo.Default__Pal3AssetHelper"

command_line = [
    EDITOR, str(UPROJECT), "-unattended", "-nosplash", "-nosound", "-windowed",
    "-ResX=1920", "-ResY=1080",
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


host = None
restore_sprite = False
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
    print("title:", status(host)[:200])

    # Mesh fingerprints below exercise the procedural fallback.
    renderer = host_command(host, "effects-renderer", "stats")
    disabled = host_command(host, "effects-renderer", "procedural")
    assert str(disabled).startswith("enabled=False"), disabled
    restore_sprite = str(renderer).startswith("enabled=True")

    # 石沉溪洞 · 漂浮光点 (M01/3 H_026 loops)
    print("story:", checked(host, "start-story", "qingluan-cave-chase"))
    wait(lambda: all(t in (host_command(host, "load-state") or "") for t in ("canWalk=True", "worldLoad=False", "screen=False")),
         "cave ready", 180)
    # The checkpoint spawns on the H_065 save point; move next to an H_026
    # emitter and look around to see the floating motes.
    print("warp:", checked(host, "warp", "-804,105,1479"))
    time.sleep(3)
    detail_a = host_command(host, "effects-detail", "H_026")
    assert detail_a and detail_a != "none", "No cave motes"
    print("detail:", detail_a)
    screenshot("01-cave-motes-a")
    print("effect H_026:", checked(host, "effect", "H_026"))
    time.sleep(1.5)
    detail_b = host_command(host, "effects-detail", "H_026")
    fingerprints_a = re.findall(r":f=([0-9a-f]+)", detail_a)
    fingerprints_b = re.findall(r":f=([0-9a-f]+)", detail_b or "")
    # The debug instance is appended after the ambient instances. Compare
    # those same meshes, not a string that changed merely by adding an effect.
    assert fingerprints_a and len(fingerprints_b) >= len(fingerprints_a), "Missing particle mesh samples"
    assert fingerprints_b[:len(fingerprints_a)] != fingerprints_a, "Cave particle mesh did not animate"
    print("detail H_026:", detail_b)
    screenshot("01-cave-motes-b")
    if restore_sprite:
        host_command(host, "effects-renderer", "sprite")
        restore_sprite = False

    # 柳府 · 环境特效
    print("story:", checked(host, "start-story", "liu-residence"))
    wait(lambda: all(t in (host_command(host, "load-state") or "") for t in ("canWalk=True", "worldLoad=False", "screen=False")),
         "liu residence ready", 180)
    time.sleep(3)
    state = json.loads(host_command(host, "effects-state"))
    assert state["active"] > 0, "No Liu mansion effects"
    assert any(i["name"] == "H_M04_B" for i in state["instances"]), "Missing directional light gate"
    checks.append({"liuEffects": state["active"]})
    print("effects liu:", host_command(host, "effects"))
    screenshot("02-liu-ambient")

    # 柳府门口的传送圈 (H_087 门型效果，靠近触发) + 脚本圈 H_121
    print("warp portal:", checked(host, "warp", "611,30,-1780"))
    time.sleep(2)
    print("detail portal:", host_command(host, "effects-detail"))
    screenshot("03-liu-portal-h087")
    print("effect H_121:", checked(host, "effect", "H_121"))
    time.sleep(1.0)
    screenshot("04-liu-ring-h121")

    require_healthy(status(host), host_command(host, "load-state"))
    assert json.loads(host_command(host, "effects-state"))["active"] > 0, "Effects disappeared"
    print("--- effect log ---")
    for line in log_text().splitlines():
        if ("[pal4] effect" in line or "[effect] play" in line or
                "effect placements" in line or "scene entities" in line or
                "Error" in line):
            print(line)
finally:
    write_result(OUT, sys.exc_info()[1], checks)
    if restore_sprite:
        try:
            host_command(host, "effects-renderer", "sprite")
        except Exception:
            pass
    try:
        call(NATIVE, "StopPieSession")
    except Exception:
        pass
    if process is not None and process.poll() is None:
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)],
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    print("out:", OUT)

#!/usr/bin/env python3
"""PIE smoke test for the PAL4 instanced sprite renderer prototype."""
import json
import os
import re
import socket
import subprocess
import sys
import time
import urllib.request
from pathlib import Path
from pal4_verify import connect_or_launch, require_healthy, require_ok, write_result

ROOT = Path(__file__).resolve().parents[2]
EDITOR = os.environ.get(
    "UE_EDITOR", "D:/Code/UE5/Engine/Binaries/Win64/UnrealEditor.exe")
UPROJECT = ROOT / "SharpDemo.uproject"
DATA = os.environ.get(
    "PAL4_DATA_PATH",
    "E:/Program Files (x86)/Steam/steamapps/common/Chinese Paladin 4")
OUT = ROOT / "Saved/Review" / ("Pal4SpriteRenderer-" + time.strftime("%Y%m%d-%H%M%S"))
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
    with urllib.request.urlopen(request, timeout=90) as response:
        return json.load(response)


def wait(condition, label, seconds=180):
    deadline = time.monotonic() + seconds
    last = ""
    while time.monotonic() < deadline:
        if process is not None and process.poll() is not None:
            raise RuntimeError("editor exited during " + label)
        log = log_text()
        if any(message in log for message in ("Fatal error:", "Assertion failed", "UnrealSharp could not be initialized")):
            raise RuntimeError(f"editor failed during {label}, see {LOG}")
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
    checks.append({"command": name, "argument": argument, "result": value})
    return require_ok(value, f"{name} {argument}")


def status(host):
    return host_command(host, "status") or ""


def ready(host):
    return all(t in (host_command(host, "load-state") or "")
               for t in ("canWalk=True", "worldLoad=False", "screen=False"))


def select_renderer(host, mode):
    value = host_command(host, "effects-renderer", mode)
    expected = f"enabled={mode == 'sprite'}"
    if str(value).split(" ", 1)[0] != expected:
        raise AssertionError(f"Could not select {mode} renderer: {value!r}")


def screenshot(tag):
    requested = time.time()
    call(ASSETS, "TakeScreenshot", {"Width": 1280, "Height": 720})
    def fresh_capture():
        for path in (ROOT / "Saved/Screenshots").rglob("*.png"):
            if path.stat().st_mtime >= requested:
                data = path.read_bytes()
                if data.endswith(b"IEND\xaeB\x60\x82"):
                    return data
        return None

    output = OUT / (tag + ".png")
    output.write_bytes(wait(fresh_capture, f"screenshot {tag}", 20))
    print("shot:", output)


def renderer_stats(host, label, sprite):
    value = host_command(host, "effects-renderer", "stats") or ""
    fields = dict(item.split("=", 1) for item in value.split() if "=" in item)
    checks.append({"renderer": label, "result": value})
    print(label + ":", value)
    expected = "True" if sprite else "False"
    if fields.get("enabled") != expected:
        raise AssertionError(f"{label}: expected enabled={expected}, got {value!r}")
    counts = tuple(int(fields[name]) for name in ("batches", "instances", "updates", "submittedInstances"))
    if (sprite and min(counts) <= 0) or (not sprite and any(counts[:2])):
        raise AssertionError(f"{label}: wrong renderer workload {value!r}")


def profile(host, label, seconds=5.0):
    host_command(host, "tick-profile", "on")
    time.sleep(seconds)
    raw = host_command(host, "tick-profile", "dump")
    data = json.loads(raw)
    stages = data.get("stages", {})
    result = {key: stages.get(key, {}).get("perTickMs", 0)
              for key in ("effects", "fx.build", "fx.submit", "total")}
    print("profile", label, json.dumps(result, ensure_ascii=False))
    checks.append({"profile": label, **result})


host = None
original_renderer = None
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
    time.sleep(5)

    initial = host_command(host, "effects-renderer", "stats")
    enabled = re.match(r"enabled=(True|False)(?:\s|$)", str(initial))
    if enabled is None:
        raise AssertionError(f"Renderer status unavailable: {initial!r}")
    checks.append({"renderer": "initial", "fresh_process": process is not None, "result": initial})
    if process is None:
        # An existing editor can retain a manual selection across PIE sessions.
        original_renderer = "sprite" if enabled[1] == "True" else "procedural"
        select_renderer(host, "sprite")
    elif enabled[1] != "True":
        raise AssertionError(f"Fresh editor did not default to sprite rendering: {initial!r}")

    checked(host, "start-story", "qingluan-cave-chase")
    wait(lambda: ready(host), "cave ready", 180)
    checked(host, "warp", "-804,105,1479")
    time.sleep(2)
    renderer_stats(host, "cave sprite", True)
    detail = host_command(host, "effects-detail", "H_026")
    checks.append({"command": "effects-detail", "argument": "H_026", "result": detail})
    if not re.search(r":sprites=[1-9]\d*\b", str(detail)):
        raise AssertionError(f"Cave details did not report rendered sprite instances: {detail!r}")
    screenshot("01-cave-sprite")
    profile(host, "cave-sprite")

    # Liu gates: billboards + particles (strips/clumps remain procedural).
    checked(host, "start-story", "liu-residence")
    wait(lambda: ready(host), "liu ready", 180)
    checked(host, "warp", "611,30,-1780")
    time.sleep(3)
    renderer_stats(host, "liu sprite", True)
    screenshot("02-liu-sprite")
    profile(host, "liu-sprite")

    # Procedural fallback on the same checkpoint.
    select_renderer(host, "procedural")
    checked(host, "start-story", "liu-residence")
    wait(lambda: ready(host), "liu procedural ready", 180)
    checked(host, "warp", "611,30,-1780")
    time.sleep(3)
    renderer_stats(host, "liu procedural", False)
    screenshot("03-liu-procedural")
    profile(host, "liu-procedural")

    require_healthy(status(host), host_command(host, "load-state"))
finally:
    failure = sys.exc_info()[1]
    restore_error = None
    if original_renderer is not None:
        try:
            select_renderer(host, original_renderer)
        except Exception as error:
            restore_error = error
            checks.append({"restore_renderer": original_renderer, "error": str(error)})
    try:
        call(NATIVE, "StopPieSession")
    except Exception:
        pass
    if process is not None and process.poll() is None:
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)],
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    write_result(OUT, failure or restore_error, checks)
    print("out:", OUT)
    if failure is None and restore_error is not None:
        raise restore_error

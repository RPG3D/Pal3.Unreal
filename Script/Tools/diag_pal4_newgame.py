#!/usr/bin/env python3
"""Diagnose PAL4 'New Game': trigger the title action and log the movie path."""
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
OUT = ROOT / "Saved/Review" / ("Pal4NewGameDiag-" + time.strftime("%Y%m%d-%H%M%S"))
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
    with urllib.request.urlopen(request, timeout=60) as response:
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
        except Exception as error:
            last = str(error)
        time.sleep(1)
    raise TimeoutError(label + ": " + last)


def find_host():
    paths = call(NATIVE, "FindActorPaths", {"NameContains": "GameHostDriver", "MaxCount": 2})["ReturnValue"]
    return next((line.split(" |")[0] for line in paths.splitlines() if "PersistentLevel" in line), None)


def host_command(host, name, argument=""):
    return call(host, "ExecuteGameCommand", {"command": name, "argument": argument}).get("ReturnValue")


def screenshot(tag):
    call(ASSETS, "TakeScreenshotUI", {"Width": 1280, "Height": 720})
    time.sleep(2)
    shots = sorted((p for p in (ROOT / "Saved/Screenshots").rglob("*.png")
                    if p.stat().st_mtime >= time.time() - 10), key=lambda p: p.stat().st_mtime)
    if shots:
        target = OUT / (tag + ".png")
        target.write_bytes(shots[-1].read_bytes())
        print("shot:", target)


try:
    def launcher_visible(host):
        try:
            return json.loads(host_command(host, "host-ui"))["result"]["visible"]
        except Exception:
            return False

    def session_running(host):
        try:
            return json.loads(host_command(host, "host-status"))["running"]
        except Exception:
            return False

    wait(lambda: "Engine is initialized." in log_text(), "editor initialization", 360)
    call(NATIVE, "StartPieSession")
    host = wait(find_host, "game host", 180)
    wait(lambda: launcher_visible(host), "game menu", 180)
    host_command(host, "host-click", "host_game:pal4")
    host_command(host, "host-click", "host_start")
    wait(lambda: session_running(host), "PAL4 session", 180)
    time.sleep(10)
    print("title-action:", host_command(host, "title-action", "BtnNewGame"))
    for i in range(70):
        time.sleep(2)
        status = host_command(host, "status")
        print(f"t+{2 * (i + 1)}s status:", status)
        if i in (0, 1, 2, 4, 8, 14, 20, 30, 45, 60):
            screenshot(f"newgame-{2 * (i + 1)}s")
    print("--- [pal4] log lines ---")
    for line in log_text().splitlines():
        if "[pal4]" in line or "movie" in line.lower() or "bink" in line.lower():
            print(line)
    print("--- cache ---")
    for path in sorted((ROOT / "Saved/Movies/PAL4").glob("*")):
        print(path, path.stat().st_size)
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

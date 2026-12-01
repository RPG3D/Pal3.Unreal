#!/usr/bin/env python3
"""Skip the two opening CGs and capture the giArenaLoad loading screen."""
import json
import os
import signal
import socket
import subprocess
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
OUT = ROOT / "Saved/Review" / ("Pal4SceneLoading-" + time.strftime("%Y%m%d-%H%M%S"))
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
        headers={"Content-Type": "application/json"}, method="PUT")
    with urllib.request.urlopen(request, timeout=60) as response:
        return json.load(response)


def wait(condition, label, seconds=300):
    deadline = time.monotonic() + seconds
    last = ""
    while time.monotonic() < deadline:
        if process.poll() is not None:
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
    paths = call(NATIVE, "FindActorPaths", {"NameContains": "GameHostDriver", "MaxCount": 2})["ReturnValue"]
    return next((line.split(" |")[0] for line in paths.splitlines() if "PersistentLevel" in line), None)


def host_command(host, name, argument=""):
    return call(host, "ExecuteGameCommand", {"command": name, "argument": argument}).get("ReturnValue")


def status(host):
    return host_command(host, "status") or ""


def screenshot(tag):
    call(ASSETS, "TakeScreenshotUI", {"Width": 1280, "Height": 720})
    time.sleep(1.5)
    shots = sorted((p for p in (ROOT / "Saved/Screenshots").rglob("*.png")
                    if p.stat().st_mtime >= time.time() - 10), key=lambda p: p.stat().st_mtime)
    if shots:
        target = OUT / (tag + ".png")
        target.write_bytes(shots[-1].read_bytes())
        print("shot:", target)


try:
    wait(lambda: "Engine is initialized." in log_text(), "editor initialization", 360)
    call(NATIVE, "StartPieSession")
    host = wait(find_host, "game host", 180)
    wait(lambda: json.loads(host_command(host, "host-ui"))["result"]["visible"], "game menu", 180)
    host_command(host, "host-click", "host_game:pal4")
    host_command(host, "host-click", "host_start")
    wait(lambda: json.loads(host_command(host, "host-status"))["running"], "PAL4 session", 180)
    time.sleep(8)
    print("new game:", host_command(host, "title-action", "BtnNewGame"))
    wait(lambda: "movie=1A.bik" in status(host), "first movie", 60)
    time.sleep(4)
    screenshot("first-video")
    print("skip 1A:", host_command(host, "skip-movie"))
    wait(lambda: "movie=Pal4A.bik" in status(host), "second movie", 60)
    print("skip Pal4A:", host_command(host, "skip-movie"))
    time.sleep(0.1)
    screenshot("scene-loading")
    for i in range(30):
        time.sleep(0.5)
        print(f"t+{0.5 * (i + 1):.1f}s:", status(host))
        if i in (1, 2, 3, 5, 8, 12):
            screenshot(f"scene-{0.5 * (i + 1):.1f}s")
    print("--- arena/loading log ---")
    for line in log_text().splitlines():
        if "giArenaLoad" in line or "enter " in line or "loading" in line.lower():
            print(line)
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

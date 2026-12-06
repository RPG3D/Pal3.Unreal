#!/usr/bin/env python3
"""Verify the PAL4 in-game sound settings panel through the real menu actions.

The script backs up Saved/PAL4Audio.json, drives the game-menu/audio-menu
actions over RC, checks the persisted JSON and restores the original file.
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
from pal4_verify import connect_or_launch, require_ok, require_healthy, write_result

ROOT = Path(__file__).resolve().parents[2]
EDITOR = os.environ.get(
    "UE_EDITOR", "D:/Code/UE5/Engine/Binaries/Win64/UnrealEditor.exe")
UPROJECT = ROOT / "SharpDemo.uproject"
DATA = os.environ.get(
    "PAL4_DATA_PATH",
    "E:/Program Files (x86)/Steam/steamapps/common/Chinese Paladin 4",
)
SETTINGS = ROOT / "Saved/PAL4Audio.json"
OUT = ROOT / "Saved/Review" / ("Pal4AudioSettings-" + time.strftime("%Y%m%d-%H%M%S"))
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

# Start from defaults and restore the previous file in finally.
original = SETTINGS.read_bytes() if SETTINGS.exists() else None
if original is not None:
    (OUT / "PAL4Audio.json.orig").write_bytes(original)
SETTINGS.unlink(missing_ok=True)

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


def sound_stats(host):
    return host_command(host, "sound-stats") or ""


def volumes(text):
    bgm = re.search(r"bgm=([0-9.]+)", text)
    voice = re.search(r"voice=([0-9.]+)", text)
    assert bgm and voice, "Missing volumes in " + text
    return float(bgm.group(1)), float(voice.group(1))


def screenshot(tag):
    # TakeScreenshot captures only the 3D viewport; TakeScreenshotUI includes
    # the Slate/UMG menus we need to inspect.
    call(ASSETS, "TakeScreenshotUI", {"Width": 1280, "Height": 720})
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

    print("menu open:", checked(host, "menu-action", "open"))
    print("audio open:", checked(host, "menu-action", "pal4_menu_audio"))
    wait(lambda: "bgm=1 voice=1" in sound_stats(host), "default volumes", 30)
    time.sleep(1)
    screenshot("01-audio-settings")

    print("bgm -:", checked(host, "menu-action", "pal4_audio_bgm_minus"))
    print("voice -:", checked(host, "menu-action", "pal4_audio_voice_minus"))
    checked(host, "menu-action", "pal4_audio_voice_minus")
    stats = sound_stats(host)
    checks.append({"sound-stats": stats})
    print("stats:", stats)
    assert volumes(stats) == (0.9, 0.8), "Volumes not applied: " + stats

    wait(lambda: SETTINGS.exists(), "settings file", 30)
    saved = json.loads(SETTINGS.read_text(encoding="utf-8"))
    checks.append({"file": saved})
    print("file:", saved)
    assert abs(saved["BgmVolume"] - 0.9) < 1e-4, "BGM volume not persisted"
    assert abs(saved["VoiceVolume"] - 0.8) < 1e-4, "Voice volume not persisted"
    screenshot("02-audio-settings-adjusted")

    print("close:", checked(host, "menu-action", "pal4_audio_close"))
    # Restore 100/100 through the same UI actions, then close the game menu.
    checked(host, "menu-action", "pal4_menu_audio")
    checked(host, "menu-action", "pal4_audio_bgm_plus")
    checked(host, "menu-action", "pal4_audio_voice_plus")
    checked(host, "menu-action", "pal4_audio_voice_plus")
    checked(host, "menu-action", "pal4_audio_close")
    stats = sound_stats(host)
    checks.append({"sound-stats-restored": stats})
    assert volumes(stats) == (1.0, 1.0), "Volumes not restored: " + stats
    checked(host, "menu-action", "pal4_menu_resume")

    require_healthy(status(host), host_command(host, "load-state"))
    print("--- audio log ---")
    for line in log_text().splitlines():
        if "[pal4] sfx" in line or "[pal4] effect sound" in line:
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
    if original is not None:
        SETTINGS.write_bytes(original)
    else:
        SETTINGS.unlink(missing_ok=True)
    print("out:", OUT)

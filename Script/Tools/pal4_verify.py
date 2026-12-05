"""Shared RC checks. Attach to the existing editor and never silently open a second one."""
import json
import csv
import io
import os
import subprocess
import urllib.request
from pathlib import Path


def connect_or_launch(root, port, command, env, log):
    base = os.environ.get("PAL4_RC_URL", "http://127.0.0.1:30010").rstrip("/")
    body = json.dumps({"objectPath": "/Script/SharpDemo.Default__Pal3DebugOverlay",
                       "functionName": "FindActorPaths",
                       "parameters": {"NameContains": "GameHostDriver", "MaxCount": 2}}).encode()
    try:
        request = urllib.request.Request(base + "/remote/object/call", body,
                                        {"Content-Type": "application/json"}, method="PUT")
        with urllib.request.urlopen(request, timeout=4) as response:
            result = json.load(response)
        if "ReturnValue" not in result:
            raise RuntimeError("Existing RC endpoint has no PAL4 debug API")
        return base, None, Path(os.environ.get("PAL4_EDITOR_LOG", str(Path(root) / "Saved/Logs/SharpDemo.log")))
    except (OSError, ValueError):
        if os.environ.get("PAL4_RC_URL"):
            raise RuntimeError("The requested editor RC endpoint is unavailable")

    if os.name == "nt":
        running = subprocess.run(["tasklist", "/FO", "CSV", "/NH"],
                                 capture_output=True, text=True, check=True).stdout
        editor_names = {"unrealeditor.exe", "unrealeditor-cmd.exe"}
        if any(row and row[0].casefold() in editor_names for row in csv.reader(io.StringIO(running))):
            raise RuntimeError("An editor is already running but RC is unavailable; refusing to open another")
    # Launching is explicit on other hosts, where tasklist cannot check ownership.
    elif os.environ.get("PAL4_VERIFY_LAUNCH") != "1":
        raise RuntimeError("Set PAL4_RC_URL to the editor, or PAL4_VERIFY_LAUNCH=1 to launch one")
    stream = (Path(log).parent / "stdout.log").open("w")
    process = subprocess.Popen(command, cwd=root, env=env, stdout=stream, stderr=subprocess.STDOUT)
    stream.close()
    return f"http://127.0.0.1:{port}", process, log


def require_ok(result, label):
    if result != "ok" and not str(result).startswith("ok "):
        raise AssertionError(f"{label}: expected ok, got {result!r}")
    return result


def require_healthy(status, state):
    if "faults=0" not in status or "aborts=0" not in status:
        raise AssertionError("VM fault/abort: " + status)
    for token in ("canWalk=True", "worldLoad=False", "screen=False"):
        if token not in state:
            raise AssertionError("Not ready: " + state)


def write_result(out, error, checks):
    (Path(out) / "Result.json").write_text(json.dumps({
        "passed": error is None, "error": None if error is None else str(error), "checks": checks,
    }, ensure_ascii=False, indent=2), encoding="utf-8")

"""Compare live Liu gate geometry with its original GOB/EFT configuration via RC.

Requires an existing editor, initially outside PIE. Does not launch an editor.
"""
import json
import math
import os
import time
import urllib.request
from pathlib import Path

from pal4_verify import require_healthy, require_ok, write_result

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "Saved/Review" / ("Pal4GateDirections-" + time.strftime("%Y%m%d-%H%M%S"))
BASE = os.environ.get("PAL4_RC_URL", "http://127.0.0.1:30010").rstrip("/")
NATIVE = "/Script/SharpDemo.Default__Pal3DebugOverlay"
ASSETS = "/Script/SharpDemo.Default__Pal3AssetHelper"


def call(path, function, parameters=None):
    req = urllib.request.Request(BASE + "/remote/object/call", json.dumps({
        "objectPath": path, "functionName": function, "parameters": parameters or {},
    }).encode(), {"Content-Type": "application/json"}, method="PUT")
    with urllib.request.urlopen(req, timeout=30) as response:
        result = json.load(response)
    if result == {} and function in ("StartPieSession", "StopPieSession", "TakeScreenshotUI"):
        return None
    if "ReturnValue" not in result:
        raise RuntimeError(str(result))
    return result["ReturnValue"]


def wait(condition, label, seconds=180):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        result = condition()
        if result:
            return result
        time.sleep(.2)
    raise TimeoutError(label)


def find_host():
    paths = call(NATIVE, "FindActorPaths", {"NameContains": "GameHostDriver", "MaxCount": 2})
    return next((line.split(" |")[0] for line in paths.splitlines() if "PersistentLevel" in line), None)


def authored_normal(rotation):
    # GOB local Z/Y/X column-vector rotations, expressed as row-vector X/Y/Z.
    x, y, z = map(math.radians, rotation)
    nx, ny, nz = 0, -math.sin(x), math.cos(x)
    nx, nz = nx * math.cos(y) + nz * math.sin(y), -nx * math.sin(y) + nz * math.cos(y)
    return [nx * math.cos(z) - ny * math.sin(z), nx * math.sin(z) + ny * math.cos(z), nz]


def screenshot(tag):
    since = time.time()
    call(ASSETS, "TakeScreenshotUI", {"Width": 1920, "Height": 1080})
    time.sleep(1)
    shots = [p for p in (ROOT / "Saved/Screenshots").rglob("*.png") if p.stat().st_mtime >= since - .1]
    if not shots:
        raise AssertionError("Missing screenshot " + tag)
    (OUT / (tag + ".png")).write_bytes(max(shots, key=lambda p: p.stat().st_mtime).read_bytes())


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    checks, failure, started = [], None, False
    try:
        if find_host():
            raise RuntimeError("PIE is already active; stop it before this test")
        call(NATIVE, "StartPieSession"); started = True
        host = wait(find_host, "GameHost")

        def cmd(name, argument=""):
            return call(host, "ExecuteGameCommand", {"command": name, "argument": argument})

        def ok(name, argument=""):
            result = cmd(name, argument)
            require_ok(result, name)
            return result

        def ready():
            return all(x in cmd("load-state") for x in ("canWalk=True", "worldLoad=False", "screen=False"))

        wait(lambda: json.loads(cmd("host-ui"))["result"]["visible"], "launcher")
        assert json.loads(cmd("host-select", "pal4"))["ok"]
        assert json.loads(cmd("host-start"))["ok"]
        wait(lambda: json.loads(cmd("host-status"))["running"], "PAL4")
        ok("start-story", "liu-residence"); wait(ready, "Liu scene")
        assert cmd("night", "on") == "night"
        placements = json.loads(cmd("effect-placements"))
        directions = [p for p in placements if p["gob"].startswith("effDir")]
        assert len(directions) == 8
        examples = directions + [next(p for p in placements if p["gob"] == "effRan02"),
                                 next(p for p in placements if p["gob"] == "effwall03")]
        for p in examples:
            normal = authored_normal(p["rotation"])
            position = p["position"]
            eye = [position[i] + normal[i] * 450 + (110 if i == 1 else 0) for i in range(3)]
            ok("warp", ",".join(map(str, eye)))
            ok("camera", ",".join(map(str, eye + [position[0], position[1] + 60, position[2]])))

            def rendered():
                state = json.loads(cmd("effects-state"))
                return next((i for i in state["instances"] if i["gob"] == p["gob"]), None)

            first = wait(rendered, p["gob"])
            assert max(abs(a - b) for a, b in zip(first["rotation"], p["rotation"])) < .001
            strips = [o for o in first["objects"] if o["kind"] == "Strip" and o["visible"]]
            assert strips, "No visible plane for " + p["gob"]
            for obj in strips:
                assert sum(a * b for a, b in zip(obj["normal"], normal)) > .999, (p, obj)
            time.sleep(.2)
            second = rendered()
            assert second is not None
            a = next((o for o in first["objects"] if o["label"] == "tdt.1"), None)
            b = next((o for o in second["objects"] if o["label"] == "tdt.1"), None)
            if p["effect"] == "H_M04_C":
                assert a is None and b is None, "Blocked gate gained a central spiral"
            else:
                assert a is not None and b is not None
                delta = b["rotation"][2] - a["rotation"][2]
                assert delta * (1 if p["effect"] == "H_M04_B" else -1) > 0, p
            checks.append({"gob": p["gob"], "effect": p["effect"], "rotation": first["rotation"], "normal": normal})
            print("PASS", p["gob"], p["effect"], first["rotation"], flush=True)
            if p["gob"] in ("effDir01", "effDir05", "effRan02", "effwall03"):
                screenshot(p["gob"])

        # Geometry fingerprints must change, not only diagnostic age fields.
        before = cmd("effects-detail", "H_M04_B"); time.sleep(.2)
        assert before != cmd("effects-detail", "H_M04_B") and before != "none"
        require_healthy(cmd("status"), cmd("load-state"))
        ok("camera", "clear")
        ok("script-fn", "func7001"); wait(ready, "night maze introduction")
        ok("script-fn", "func7003"); wait(ready, "original gate teleport")
        require_healthy(cmd("status"), cmd("load-state"))
        assert "night=True" in cmd("load-state") and "stick=True" in cmd("load-state")
        checks.append({"afterTeleport": cmd("status")})
    except Exception as error:
        failure = error
        raise
    finally:
        write_result(OUT, failure, checks)
        if started:
            call(NATIVE, "StopPieSession")
        print("out:", OUT, flush=True)


if __name__ == "__main__":
    main()

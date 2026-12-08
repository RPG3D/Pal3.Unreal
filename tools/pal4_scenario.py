"""Scenario orchestration lives in this independent client, never in the game process."""
import argparse
import json
import os
import re
from pathlib import Path
import time
from pal4_client import connect, connection_arguments


def healthy(state):
    if state.get("faults") or state.get("aborts"):
        raise RuntimeError("VM fault/abort: " + json.dumps(state, ensure_ascii=False))


def matches(state, step, until="state"):
    healthy(state)
    ready = {"state": True, "idle": state.get("canWalk") and not state.get("eventRunning") and not state.get("dialog") and not state.get("worldLoading"),
             "prompt": state.get("prompt") is not None, "dialog": state.get("dialog") is not None}.get(until)
    if ready is None:
        raise ValueError("Unknown wait condition: " + until)
    return ready and all(state.get(k) == step[k] for k in ("scene", "block", "dataBlock", "progress", "canWalk", "night", "function", "parallelRunning", "worldMapOpen") if k in step) and (
        "minProgress" not in step or state["progress"] >= step["minProgress"])


def run(client, scenario, out):
    out.mkdir(parents=True, exist_ok=True)
    results, shortcuts = [], []
    error = None
    final = None
    try:
        validate_scenario(scenario)
        if client.info["capabilities"].get("game") == "host":
            host = client.call("host-status", "")
            if not host.get("running"):
                for command, argument in (("host-select", "pal4"), ("host-start", "")):
                    response = client.call(command, argument)
                    if not response.get("ok"):
                        raise RuntimeError(f"{command} refused: {response}")
        for index, step in enumerate(scenario["steps"]):
            action = step["action"]
            before = client.call("status")
            started = time.monotonic()
            try:
                if action in ("new", "checkpoint") and index != 0:
                    raise ValueError("Checkpoint/new may only seed the first step")
                if action == "wait":
                    state = before
                    until = step.get("until", "idle")
                    budget = step.get("maxFrames", 60000)
                    if not 0 < budget <= 600000:
                        raise ValueError("Invalid wait budget")
                    elapsed = 0
                    while not matches(state, step, until):
                        if elapsed >= budget or time.monotonic() - started > budget / 60 + 30:
                            raise TimeoutError("Wait timed out: " + until)
                        if until == "idle" and state.get("prompt") is not None:
                            raise RuntimeError("Explicit choice required")
                        count = min(60, budget - elapsed)
                        previous_tick = state.get("tick", 0)
                        state = client.pulse(count)
                        if client.info["capabilities"].get("simulatedClock"):
                            advanced = state.get("tick", previous_tick) - previous_tick
                            elapsed += advanced
                            if not advanced:
                                time.sleep(.05)  # ffmpeg I/O uses wall time, not simulated frames
                        else:
                            elapsed += 12
                    data = state
                elif action == "wait-object":
                    for frame in range(step.get("maxFrames", 600)):
                        inspected = client.call("inspect")
                        healthy(inspected["state"])
                        target = next((o for o in inspected["objects"] if o["name"] == step["target"]), None)
                        if target is None:
                            raise RuntimeError("Object missing: " + step["target"])
                        if target["visible"] == step["visible"]:
                            data = inspected["state"]
                            break
                        client.pulse(1)
                    else:
                        raise TimeoutError("Object state timed out: " + step["target"])
                elif action == "expect":
                    if not matches(before, step):
                        raise AssertionError("State assertion failed: " + json.dumps(before, ensure_ascii=False))
                    if "item" in step and client.call("item-count", {"id": step["item"]["id"]})["count"] < step["item"]["count"]:
                        raise AssertionError("Inventory assertion failed")
                    data = before
                elif action == "bookmark":
                    name = step["id"]
                    if not re.fullmatch(r"[a-z0-9][a-z0-9-]{0,79}", name):
                        raise ValueError("Invalid bookmark id")
                    snapshot = client.call("snapshot")
                    point = {"id": name, "label": step["label"], "scene": snapshot["scene"], "block": snapshot["block"],
                             "dataBlock": snapshot["dataBlock"], "progress": snapshot["globals"][0],
                             "x": snapshot["position"]["x"], "y": snapshot["position"]["y"], "z": snapshot["position"]["z"],
                             "angle": snapshot["angle"], "source": "continuous:" + scenario["name"],
                             "validation": "recorded", "snapshot": snapshot}
                    bookmarks = out / "Bookmarks"
                    bookmarks.mkdir(exist_ok=True)
                    (bookmarks / (name + ".json")).write_text(json.dumps(point, ensure_ascii=False, indent=2), encoding="utf-8")
                    data = {"bookmark": name}
                else:
                    args = {k: v for k, v in step.items() if k not in ("action", "label")}
                    if action == "choose":
                        if not before.get("prompt"):
                            raise RuntimeError("No pending choice")
                        if "expectChoices" in args and before["prompt"]["choices"] != args.pop("expectChoices"):
                            raise AssertionError("Unexpected choice list")
                        args["id"] = before["prompt"]["id"]
                    data = client.call(action, args)
                    if action in ("walk", "walk-trigger"):
                        operation = data["operation"]["id"]
                        state = data
                        while state["operation"]["status"] == "running":
                            if time.monotonic() - started > args.get("maxFrames", 12000) / 60 + 30:
                                raise TimeoutError("Movement timed out")
                            state = client.pulse()
                            healthy(state)
                            if state["operation"]["id"] != operation:
                                raise RuntimeError("Movement operation was replaced")
                        if state["operation"]["status"] != "completed":
                            raise RuntimeError(state["operation"]["error"] or "Movement interrupted")
                        data = state
                    if action in ("teleport", "fire", "machine-script", "travel"):
                        shortcuts.append({"index": index, **step})
                final = client.call("status")
                healthy(final)
                results.append({"index": index, "action": action, "label": step.get("label", action), "passed": True, "before": before, "after": final, "data": data})
                print(f"[{index + 1}] {step.get('label', action)}: {final.get('scene')}/{final.get('block')} progress={final.get('progress')}", flush=True)
            except Exception as e:
                try:
                    failed_state = client.call("status")
                except Exception:
                    failed_state = None
                results.append({"index": index, "action": action, "passed": False, "before": before, "after": failed_state, "error": str(e)})
                raise
    except Exception as e:
        error = str(e)
        print("FAIL:", error, flush=True)
    finally:
        try:
            diagnostics = client.call("diagnostics") if client.info["capabilities"].get("diagnostics") else None
        except Exception as e:
            diagnostics = {"error": str(e)}
        result = {"schema": 1, "name": scenario.get("name"), "passed": error is None, "error": error,
                  "clientPid": os.getpid(), "server": client.info, "final": final, "shortcuts": shortcuts, "steps": results,
                  "diagnostics": diagnostics,
                  "scope": "Script/state flow; see server capabilities and stub counts; not battle, visual or device acceptance"}
        (out / "Result.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
    return 0 if error is None else 3


def validate_scenario(scenario):
    if scenario.get("schema") != 1 or not scenario.get("steps"):
        raise ValueError("Invalid/empty scenario")
    if set(scenario) - {"schema", "name", "description", "steps"}:
        raise ValueError("Unknown scenario properties")
    if scenario["steps"][0]["action"] not in ("new", "checkpoint"):
        raise ValueError("Start with new or checkpoint")
    state = {"scene", "block", "dataBlock", "progress", "canWalk", "night", "function", "parallelRunning", "minProgress", "worldMapOpen"}
    fields = {"new": set(), "checkpoint": {"id", "point"}, "wait": state | {"until", "maxFrames"},
              "wait-object": {"target", "visible", "maxFrames"}, "machine-script": {"target", "scriptIndex", "reason"},
              "travel": {"destination", "reason"},
              "expect": state | {"item"}, "inspect": set(), "bookmark": {"id"},
              "teleport": {"position", "snapToFloor", "angle", "reason"},
              "walk": {"points", "speed", "maxFrames", "expectFunction"},
              "walk-trigger": {"trigger", "points", "speed", "maxFrames"}, "fire": {"trigger", "reason"},
              "interact": {"target"}, "touch": {"target"}, "earth-pearl": set(), "choose": {"index", "expectChoices"}, "advance": set(), "jump": {"charge"}, "auto": {"enabled"}}
    for index, step in enumerate(scenario["steps"]):
        action = step.get("action")
        if action not in fields:
            raise ValueError("Unknown action: " + str(action))
        unknown = set(step) - fields[action] - {"action", "label"}
        if unknown:
            raise ValueError(f"Step {index + 1} has unknown fields: {sorted(unknown)}")
        if action == "expect" and not (set(step) & (state | {"item"})):
            raise ValueError("An expect step must assert something")
        if index and action in ("new", "checkpoint"):
            raise ValueError("No hidden scene/progress reset in a continuous scenario")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    connection_arguments(parser)
    parser.add_argument("scenario", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    return run(connect(args), json.loads(args.scenario.read_text(encoding="utf-8-sig")), args.output)


if __name__ == "__main__":
    raise SystemExit(main())

"""Build and validate checkpoint metadata by commanding an independent CLI server.

Original .dat files stay on the server. This client receives metadata only;
progress/placement-only starts are not presented as complete original saves.
"""
import argparse
import json
import math
from pathlib import Path
import time
from pal4_client import connect, connection_arguments


def validate_names(points):
    seen = set()
    for point in points:
        for name in [point["id"], *(point.get("aliases") or [])]:
            if not name or name.casefold() in seen:
                raise ValueError("Duplicate/empty checkpoint id or alias: " + name)
            seen.add(name.casefold())


def validate(client, point, frames=30000):
    state = client.call("checkpoint", {"point": point})
    ticks = 0
    while ticks < frames:
        if state.get("faults") or state.get("aborts"):
            return "vm-error", state
        if state.get("prompt"):
            return "choice-required", state
        if ticks and state.get("canWalk") and not state.get("dialog") and not state.get("worldLoading"):
            if state["scene"] != point["scene"] or state["block"] != point["block"]:
                return "redirected", state
            if state.get("dataBlock") != (point.get("dataBlock") or point["block"]):
                return "data-block-mismatch", state
            if point.get("restorePositionAfterInit") or point.get("snapshot"):
                if any(abs(state["position"][i] - point[k]) > .1 for i, k in enumerate(("x", "y", "z"))):
                    return "spawn-mismatch", state
            if point.get("snapshot") and state["progress"] != point["progress"]:
                return "state-mismatch", state
            return "ready-replay" if state["dialogs"] else "ready", state
        state = client.pulse(300)
        ticks += 300
    return "timeout", state


def build(client, seed, output, bookmarks=None):
    output.mkdir(parents=True, exist_ok=True)
    if not client.info["capabilities"].get("simulatedClock"):
        raise ValueError("Bulk catalog validation requires a CLI server, not an active device game")
    points = [p for p in seed["points"] if not p.get("source", "").startswith("original-save:")]
    for p in points:
        p.setdefault("source", "curated")
        p["aliases"] = [a for a in p.get("aliases") or [] if not a.startswith("save-")]
    if bookmarks:
        for path in sorted(bookmarks.glob("*.json")):
            point = json.loads(path.read_text(encoding="utf-8-sig"))
            same = next((p for p in points if all(p.get(k) == point.get(k) for k in ("scene", "block", "progress")) and
                (p.get("dataBlock") or p["block"]) == (point.get("dataBlock") or point["block"]) and all(
                p.get(k) is not None and abs(p[k] - point[k]) < 1 for k in ("x", "y", "z"))), None)
            if same:
                same["snapshot"] = point["snapshot"]
                same["source"] = point["source"]
                if same["id"] != point["id"] and point["id"] not in same["aliases"]:
                    same["aliases"].append(point["id"])
            else:
                point["aliases"] = []
                points.append(point)
    reports = []
    for slot in client.call("source-saves"):
        position = slot["position"]
        xyz = [position[k] for k in ("x", "y", "z")]
        floors = client.call("locate", {"scene": slot["scene"], "position": xyz})
        raw_block = slot["block"]
        floor = floors[0] if floors else None
        for candidate in floors:
            if candidate["block"] == raw_block and candidate["error"] <= (floor["error"] + .5):
                floor = candidate
                break
        block = floor["block"] if floor and floor["error"] <= 40 else raw_block
        data_block = slot.get("dataBlock") or raw_block
        if data_block == raw_block and block != raw_block:
            data_block = block
        label = client.call("describe", {"scene": slot["scene"], "block": block, "progress": slot["progress"]})
        parts = [label["chapter"]]
        if label["title"]:
            parts.append(label["title"])
        parts.append(slot["title"] if not slot["title"].startswith("FOR_") else label["area"] or slot["scene"])
        point = {"id": f"save-{slot['index']:03}", "label": " · ".join(p for p in parts if p) + f" [{slot['progress']}]",
                 "scene": slot["scene"], "block": block, "dataBlock": data_block, "progress": slot["progress"],
                 "x": xyz[0], "y": xyz[1], "z": xyz[2], "angle": slot.get("angle"), "restorePositionAfterInit": True,
                 "source": f"original-save:{slot['index']}", "validation": "candidate"}
        # Keep scan identity/coordinates/labels independent of old manual and
        # continuous checkpoints, even when their positions happen to match.
        # Only scanned points are listed by the game menu.
        point["validation"] = "no-floor" if not floor or floor["error"] > 40 else "candidate"
        points.append(point)
        reports.append({"slot": slot["index"], "rawBlock": raw_block, "resolvedBlock": block, "dataBlock": data_block, "floor": floor})
    validate_names(points)
    for point in points:
        before = time.monotonic()
        try:
            if point.get("validation") == "no-floor":
                status, state = "no-floor", None
            else:
                status, state = validate(client, point)
            if point.get("source", "").startswith("original-save:") and int(point["source"].split(":")[1]) >= 94:
                status = "developer-" + status
            point["validation"] = status
            if state:
                point["expectedProgress"] = state["progress"]
            reports.append({"id": point["id"], "validation": status, "state": state, "seconds": time.monotonic() - before})
        except Exception as e:
            point["validation"] = "error"
            reports.append({"id": point["id"], "validation": "error", "error": str(e)})
        print(point["id"], point["validation"], flush=True)
    points.sort(key=lambda p: (p["progress"], p["id"]))
    result = {"schema": 1, "scope": "Original save metadata starts plus continuous port-native snapshots; init smoke only, no original VM/battle restoration", "points": points}
    (output / "StoryPoints.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
    ready = sum(p["validation"] in ("ready", "ready-replay") for p in points)
    developer = sum(p["validation"].startswith("developer-") for p in points)
    summary = {"clientPid": __import__("os").getpid(), "server": client.info, "points": len(points), "ready": ready,
               "developer": developer, "unavailable": len(points) - ready - developer, "reports": reports}
    (output / "Validation.json").write_text(json.dumps(summary, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"Catalog: {ready} ready, {developer} developer, {summary['unavailable']} unavailable", flush=True)
    return 0 if all(p["validation"] in ("ready", "ready-replay") or p["validation"].startswith("developer-") for p in points) else 4


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    connection_arguments(parser)
    parser.add_argument("--seed", type=Path, default=Path("Script/Pal4.Core/Resources/StoryPoints.json"))
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--bookmarks", type=Path, help="Full port-native state recorded by a continuous scenario")
    args = parser.parse_args()
    return build(connect(args), json.loads(args.seed.read_text(encoding="utf-8-sig")), args.output, args.bookmarks)


if __name__ == "__main__":
    raise SystemExit(main())

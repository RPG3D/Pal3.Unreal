"""Real-story regression for all PAL4 party views and model-backed effects.

Uses the existing editor and RC game commands. Never launches another editor.
"""
import json
import time
from pathlib import Path

import verify_pal4_decisions as rc
from pal4_verify import require_ok, require_healthy, write_result

OUT = rc.ROOT / "Saved/Review" / ("Pal4PartyAndLanterns-" + time.strftime("%Y%m%d-%H%M%S"))


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    rc.OUT = OUT
    checks, failure, started = [], None, False
    auto = rc.ROOT / "Saved/PAL4Saves/slot_0.json"
    before_auto = auto.read_bytes() if auto.exists() else None
    try:
        if rc.find_host():
            raise RuntimeError("PIE is already active")
        rc.call(rc.NATIVE, "StartPieSession"); started = True
        host = rc.wait(rc.find_host, "GameHost")

        def cmd(name, argument=""):
            return rc.call(host, "ExecuteGameCommand", {"command": name, "argument": argument})

        def ok(name, argument=""):
            result = cmd(name, argument); require_ok(result, name); return result

        def ready():
            return all(x in cmd("load-state") for x in ("canWalk=True", "worldLoad=False", "screen=False"))

        def party():
            return json.loads(cmd("party-state"))

        def manual_dialogue():
            ok("menu-action", "open"); ok("menu-action", "pal4_menu_auto"); ok("menu-action", "pal4_menu_resume")
            assert "autoDialogue=False" in cmd("status")

        def show_from_story(function, slot):
            ok("script-fn", function)
            end = time.monotonic() + 100
            while time.monotonic() < end:
                state = party(); row = next(p for p in state if p["slot"] == slot)
                if row["requestedVisible"] and row["renderedVisible"]:
                    checks.append({"function": function, "party": state})
                    print("PASS", function, "slot", slot, "model", row["model"], flush=True)
                    return row
                status = cmd("status")
                assert "faults=0" in status and "aborts=0" in status, status
                if "movie=-" not in status: ok("skip-movie")
                prompt = json.loads(cmd("prompt-state"))
                assert not prompt["active"], "Unexpected plot decision; do not auto-answer"
                ok("advance"); time.sleep(.12)
            raise TimeoutError("Rendered party slot " + str(slot))

        def portrait(row, tag):
            p = row["position"]
            eye = [p[0] + 240, p[1] + 140, p[2] + 340]
            target = [p[0], p[1] + 65, p[2]]
            ok("camera", ",".join(map(str, eye + target))); time.sleep(.3)
            rc.screenshot(tag); ok("camera", "clear")

        rc.wait(lambda: json.loads(cmd("host-ui"))["result"]["visible"], "launcher")
        assert json.loads(cmd("host-select", "pal4"))["ok"]
        assert json.loads(cmd("host-start"))["ok"]
        rc.wait(lambda: json.loads(cmd("host-status"))["running"], "PAL4")
        ok("start-story", "liu-residence"); rc.wait(ready, "Liu staged loading")
        cached = party()
        assert len(cached) == 3 and all(p["loaded"] for p in cached)
        assert {p["slot"]: p["model"] for p in cached} == {1: "103", 2: "106", 3: "105"}
        assert "gobs=13 " in cmd("status"), "EFT editor reference meshes must not be drawn as props"
        assert cmd("night", "on") == "night"
        time.sleep(.3)
        effect_state = json.loads(cmd("effects-state"))
        assert any(i["weather"] and i["name"] == "w_fog_L3" and
            sum(o["particles"] for o in i["objects"]) >= 200 for i in effect_state["instances"]), "Missing dynamic purple weather"
        assert any(i["name"] == "H_068" and any(o["kind"] == "Clump" and "OQ18" in o["model"]
            for o in i["objects"]) for i in effect_state["instances"]), "Missing real lantern clump"
        checks.append({"lanternEffects": effect_state, "cachedParty": cached})
        ok("warp", "1280.8,-.67,1024.12")
        ok("camera", "1410,190,1410,1248,100,1118"); time.sleep(.4)
        rc.screenshot("01-lantern-models"); ok("camera", "clear")
        manual_dialogue()
        row = show_from_story("func2002", 2); assert row["model"] == "106"
        portrait(row, "02-liu-mengli")

        # A block change reuses the bounded model cache and hides old actors.
        actors = {p["slot"]: p["actor"] for p in party()}
        ok("scene", "M05/1"); rc.wait(ready, "next block")
        changed = party()
        assert not any(i["weather"] for i in json.loads(cmd("effects-state"))["instances"]), "Weather leaked into another scene"
        assert all(p["loaded"] and not p["requestedVisible"] and not p["renderedVisible"] for p in changed)
        assert actors == {p["slot"]: p["actor"] for p in changed}
        require_healthy(cmd("status"), cmd("load-state"))
        checks.append({"cachedActorsAcrossBlock": changed})

        ok("start-story", "lakeside-woods"); rc.wait(ready, "M03")
        ok("global", "0=110200"); manual_dialogue()
        row = show_from_story("func2004", 3); assert row["model"] == "105"
        assert all(p["renderedVisible"] for p in party() if p["requestedVisible"])
        portrait(row, "03-murong-ziying")
        ok("start-story", "shouyang-city"); rc.wait(ready, "clean gameplay recovery")
        require_healthy(cmd("status"), cmd("load-state"))
    except Exception as error:
        failure = error
        raise
    finally:
        if started:
            rc.call(rc.NATIVE, "StopPieSession")
            if before_auto is not None:
                auto.parent.mkdir(parents=True, exist_ok=True); auto.write_bytes(before_auto)
            else:
                auto.unlink(missing_ok=True)
        write_result(OUT, failure, checks)
        print("out:", OUT, flush=True)


if __name__ == "__main__":
    main()

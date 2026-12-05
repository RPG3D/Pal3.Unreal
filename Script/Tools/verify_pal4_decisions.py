"""Exercise real PAL4 decisions and the same JSON-UMG actions through RC.

Requires an existing editor with RC enabled. Never launches another editor.
"""
import json
import os
import time
import urllib.request
from pathlib import Path

from pal4_verify import require_ok, require_healthy, write_result

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "Saved/Review" / ("Pal4Decisions-" + time.strftime("%Y%m%d-%H%M%S"))
BASE = os.environ.get("PAL4_RC_URL", "http://127.0.0.1:30010").rstrip("/")
NATIVE = "/Script/SharpDemo.Default__Pal3DebugOverlay"
ASSETS = "/Script/SharpDemo.Default__Pal3AssetHelper"


def call(path, function, parameters=None):
    request = urllib.request.Request(BASE + "/remote/object/call", json.dumps({
        "objectPath": path, "functionName": function, "parameters": parameters or {},
    }).encode(), {"Content-Type": "application/json"}, method="PUT")
    with urllib.request.urlopen(request, timeout=20) as response:
        result = json.load(response)
    if result == {} and function in ("StartPieSession", "StopPieSession", "TakeScreenshotUI"):
        return None
    if "ReturnValue" not in result:
        raise RuntimeError("RC failed: " + str(result))
    return result["ReturnValue"]


def wait(condition, label, seconds=180):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        value = condition()
        if value:
            return value
        time.sleep(0.2)
    raise TimeoutError(label)


def find_host():
    paths = call(NATIVE, "FindActorPaths", {"NameContains": "GameHostDriver", "MaxCount": 2})
    return next((line.split(" |")[0] for line in paths.splitlines() if "PersistentLevel" in line), None)


def screenshot(tag):
    since = time.time()
    call(ASSETS, "TakeScreenshotUI", {"Width": 1920, "Height": 1080})
    time.sleep(1)
    images = sorted((p for p in (ROOT / "Saved/Screenshots").rglob("*.png")
                     if p.stat().st_mtime >= since - 0.1), key=lambda p: p.stat().st_mtime)
    if not images:
        raise AssertionError("No screenshot: " + tag)
    (OUT / (tag + ".png")).write_bytes(images[-1].read_bytes())


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    checks = []
    error = None
    started = False
    try:
        if find_host():
            raise RuntimeError("PIE is already running; stop it before this verification")
        call(NATIVE, "StartPieSession")
        started = True
        host = wait(find_host, "game host")

        def cmd(name, argument=""):
            value = call(host, "ExecuteGameCommand", {"command": name, "argument": argument})
            print(name, argument[:90], str(value)[:140], flush=True)
            return value

        def ok(name, argument=""):
            value = cmd(name, argument)
            require_ok(value, name)
            checks.append({"command": name, "argument": argument, "result": value})
            return value

        def state():
            return json.loads(cmd("prompt-state"))

        def prompt():
            def ready_prompt():
                result = state()
                return result if result["active"] and result["visible"] else None
            return wait(ready_prompt, "rendered prompt")

        def ready():
            return all(t in cmd("load-state") for t in ("canWalk=True", "worldLoad=False", "screen=False"))

        wait(lambda: json.loads(cmd("host-ui"))["result"]["visible"], "launcher")
        cmd("host-click", "host_game:pal4"); cmd("host-click", "host_start")
        wait(lambda: json.loads(cmd("host-status"))["running"], "PAL4 module")
        ok("start-story", "shouyang-city"); wait(ready, "city ready")

        ok("script-fn", "func2099")
        real = prompt()
        assert real["kind"] == "Selection" and len(real["choices"]) == 2 and real["defaultIndex"] == 1
        ok("advance"); time.sleep(1)
        assert state()["id"] == real["id"], "Advance/auto dialogue answered a decision"
        screenshot("01-original-selection")
        # Same action used by Enter/Space and the widget's default selection.
        ok("prompt-action", f'{real["id"]},prompt_accept')
        wait(ready, "original No branch settled")
        require_healthy(cmd("status"), cmd("load-state"))
        checks.append({"originalChoices": real["choices"], "selected": 1})

        ok("script-fn", "func2099"); again = prompt()
        assert cmd("dialog-choose", f'{real["id"]},0') == "stale-or-invalid-choice"
        assert state()["id"] == again["id"], "Old click changed the new decision"
        ok("dialog-choose", f'{again["id"]},1'); wait(ready, "second No branch")

        preview = {"kind": "Selection", "text": "请选择一项继续。选项使用更大的行高，方便触屏操作。",
                   "choices": [f"选项 {i + 1}：这是一段较长的中文说明，用来检查手机上的行距和换行。" for i in range(7)],
                   "defaultIndex": 5}
        ok("prompt-preview", json.dumps(preview, ensure_ascii=False)); paged = prompt()
        assert len(paged["choices"]) == 7 and paged["defaultIndex"] == 5
        ok("prompt-action", f'{paged["id"]},prompt_previous_page')
        ok("prompt-action", f'{paged["id"]},prompt_next_page')
        screenshot("02-paged-touch-options")
        ok("prompt-action", f'{paged["id"]},prompt_choice_2'); wait(ready, "paged choice closed")

        ok("prompt-preview", json.dumps({"kind": "Confirmation", "text": "是否继续？"}, ensure_ascii=False))
        confirm = prompt(); assert confirm["choices"] == ["是", "否"]
        screenshot("03-confirmation")
        ok("prompt-action", f'{confirm["id"]},prompt_cancel'); wait(ready, "confirmation No closed")

        ok("prompt-preview", json.dumps({"kind": "Message", "text": "操作完成。\n按确定继续。"}, ensure_ascii=False))
        message = prompt(); assert message["kind"] == "Message"
        screenshot("04-message")
        ok("prompt-action", f'{message["id"]},prompt_ok'); wait(ready, "message closed")
        require_healthy(cmd("status"), cmd("load-state"))
        assert not state()["active"] and not state()["visible"]
    except Exception as failure:
        error = failure
        raise
    finally:
        write_result(OUT, error, checks)
        if started:
            call(NATIVE, "StopPieSession")
        print("out:", OUT, flush=True)


if __name__ == "__main__":
    main()

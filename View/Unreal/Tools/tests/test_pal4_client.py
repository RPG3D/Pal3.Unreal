"""PAL3 file-protocol correlation, cleanup and deadline regressions."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest
import uuid
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from pal4_client import FileCommandClient


class ClientChecks(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.info = {"session": uuid.uuid4().hex, "pid": os.getpid() + 1,
                     "capabilities": {"game": "pal4", "simulatedClock": True}}
        (self.root / "session.json").write_text(json.dumps(self.info), encoding="utf-8")
        self.session = self.root / self.info["session"]
        self.session.mkdir()

    def write(self, name, value):
        (self.session / name).write_text(json.dumps(value), encoding="utf-8")

    def test_only_matching_guid_response_is_used_and_cleaned(self):
        stale = uuid.uuid4().hex + ".response.json"
        self.write(stale, {"ok": True, "result": "stale"})
        client = FileCommandClient(self.root)
        def reply(name, request):
            self.assertEqual(uuid.UUID(hex=name[:32]).hex, name[:32])
            self.assertEqual(request["command"], "automation")
            self.assertEqual(json.loads(request["argument"]), {"command": "status", "arguments": {}})
            self.assertNotIn("sequence", request)
            self.write(name.replace(".request.", ".response."), {"ok": True, "result": "current"})
        with patch.object(client, "_post", side_effect=reply):
            self.assertEqual(client.call("status"), "current")
        self.assertEqual([p.name for p in self.session.iterdir()], [stale])

    def test_pal3_keeps_existing_string_arguments(self):
        client = FileCommandClient(self.root, game="pal3")
        def reply(name, request):
            self.assertEqual(request["command"], "scene")
            self.assertEqual(request["argument"], "1")
            self.write(name.replace(".request.", ".response."), {"ok": True, "result": "current"})
        with patch.object(client, "_post", side_effect=reply):
            self.assertEqual(client.call("scene", "1"), "current")

    def test_stopped_session_is_rejected(self):
        self.write("stopped.json", {"stopped": True})
        with self.assertRaisesRegex(RuntimeError, "ended"):
            FileCommandClient(self.root)

    def test_locked_response_is_retried_within_budget(self):
        client = FileCommandClient(self.root)
        original = Path.read_text
        locked = True
        def read(path, *args, **kwargs):
            nonlocal locked
            if path.name.endswith(".response.json") and locked:
                locked = False
                raise PermissionError("transient file lock")
            return original(path, *args, **kwargs)
        def reply(name, request):
            self.write(name.replace(".request.", ".response."), {"ok": True, "result": "current"})
        with patch.object(Path, "read_text", new=read), patch.object(client, "_post", side_effect=reply):
            self.assertEqual(client.call("status"), "current")

    def test_adb_calls_share_the_remaining_deadline(self):
        clock = [0.0]
        def run(args, **kwargs):
            self.assertGreater(kwargs["timeout"], 0)
            self.assertLessEqual(kwargs["timeout"], 1)
            clock[0] += .1
            if args[1:3] == ["exec-out", "cat"]:
                if args[-1].endswith("session.json"):
                    return subprocess.CompletedProcess(args, 0, json.dumps(self.info).encode())
                return subprocess.CompletedProcess(args, 1, b"", b"No such file or directory")
            if args[1] == "push" or args[-1].startswith("rm -f"):
                return subprocess.CompletedProcess(args, 0)
            self.assertEqual(args[1], "shell")
            self.assertLess(kwargs["timeout"], .95)  # upload already consumed time
            raise subprocess.TimeoutExpired(args, kwargs["timeout"])
        with patch("pal4_client.time.monotonic", side_effect=lambda: clock[0]), patch("pal4_client.subprocess.run", side_effect=run) as process:
            client = FileCommandClient("/Saved/Automation", adb="adb", timeout=1)
            with self.assertRaises(subprocess.TimeoutExpired):
                client.call("walk", {"points": [[1, 2]]})
            self.assertEqual(process.call_count, 5)  # metadata, stopped, push, mv, cleanup; no replay

    def test_adb_disconnect_cannot_be_mistaken_for_empty_history(self):
        replies = [subprocess.CompletedProcess([], 0, json.dumps(self.info).encode(), b""),
                   subprocess.CompletedProcess([], 1, b"", b"error: device offline")]
        with patch("pal4_client.subprocess.run", side_effect=replies):
            with self.assertRaisesRegex(RuntimeError, "device offline"):
                FileCommandClient("/Saved/Automation", adb="adb", timeout=1)

    def test_publication_time_is_part_of_command_timeout(self):
        client = FileCommandClient(self.root, timeout=1)
        clock = [0.0]
        def publish(name, request):
            clock[0] = 2.0
        with patch("pal4_client.time.monotonic", side_effect=lambda: clock[0]), patch.object(client, "_post", side_effect=publish):
            with self.assertRaises(TimeoutError):
                client.call("status")

    @unittest.skipUnless(os.environ.get("PAL4_DATA_PATH"), "PAL4_DATA_PATH enables the independent CLI regression")
    def test_rejected_checkpoint_preserves_the_cli_session(self):
        root = Path(__file__).resolve().parents[2]
        dll = root / "Script/Pal4.Cli/bin/Release/net10.0/Pal4.Cli.dll"
        if not dll.exists():
            self.skipTest("Build Pal4.Cli Release before the integration check")
        data = Path(os.environ["PAL4_DATA_PATH"])
        with (self.root / "server.log").open("w", encoding="utf-8") as log:
            server = subprocess.Popen(["dotnet", str(dll), "serve", str(data / "script.cpk"), str(data / "scenedata.cpk"),
                                       "--directory", str(self.root)], stdout=log, stderr=subprocess.STDOUT,
                                      creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
            client = None
            try:
                deadline = time.monotonic() + 10
                while time.monotonic() < deadline:
                    if server.poll() is not None:
                        self.fail("CLI exited: " + (self.root / "server.log").read_text(encoding="utf-8"))
                    try:
                        connection = FileCommandClient(self.root, timeout=2)
                        if connection.info["pid"] == server.pid:
                            client = connection
                            break
                    except RuntimeError:
                        pass
                    time.sleep(.05)
                self.assertIsNotNone(client, "CLI server startup timed out")
                point = {"id": "test", "label": "test", "scene": "M02", "block": "3", "progress": 20200}
                before = client.call("checkpoint", {"point": point})
                with self.assertRaisesRegex(RuntimeError, "Checkpoint refused"):
                    client.call("checkpoint", {"point": {**point, "x": 1}})
                after = client.call("status")
                for key in ("scene", "block", "progress", "position", "function", "running"):
                    self.assertEqual(before[key], after[key], key)
            finally:
                if client is not None:
                    try:
                        client.call("quit")
                    except Exception:
                        pass
                try:
                    server.wait(timeout=2)
                except subprocess.TimeoutExpired:
                    server.kill()
                    server.wait(timeout=5)


if __name__ == "__main__":
    unittest.main()

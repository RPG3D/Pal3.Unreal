"""Independent client using PAL3's GUID request/response files, locally or via adb.

This module never imports game/CLR assemblies. One client owns the mailbox at a time.
"""
import argparse
import datetime as dt
import json
import os
from pathlib import Path
import shlex
import subprocess
import sys
import tempfile
import time
import uuid

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")


class FileCommandClient:
    def __init__(self, directory, *, adb=None, serial=None, timeout=30, game=None):
        self.directory = str(directory).rstrip("/\\")
        self.adb = [adb] + (["-s", serial] if serial else []) if adb else None
        self.timeout = timeout
        if not 0 < timeout < float("inf"):
            raise ValueError("Timeout must be finite and positive")
        self._deadline = time.monotonic() + timeout
        self.info = self._read("session.json")
        if not self.info:
            raise RuntimeError("No active automation server at " + self.directory)
        self.session = self.info["session"]
        if len(self.session) != 32 or uuid.UUID(hex=self.session).hex != self.session:
            raise ValueError("Invalid server session")
        if self.info["pid"] == os.getpid() and not adb:
            raise RuntimeError("Client must be a separate process")
        self.info.setdefault("capabilities", {})
        self.game = game or self.info["capabilities"].get("game")
        if self.game in (None, "host"):
            self.game = "pal4"
        if self._read("stopped.json"):
            raise RuntimeError("This server session has ended")

    def _remaining(self):
        remaining = self._deadline - time.monotonic()
        if remaining <= 0:
            raise TimeoutError("Command I/O timed out; inspect server state before retrying")
        return remaining

    def _path(self, name):
        directory = self.directory if name == "session.json" else self.directory + "/" + self.session
        return directory + "/" + name

    def _read(self, name):
        if self.adb:
            p = subprocess.run(self.adb + ["exec-out", "cat", self._path(name)], capture_output=True, timeout=self._remaining())
            # Android toybox cat prints "cat: ...: No such file or directory"
            # on stdout, unlike desktop cat (stderr). Treat both as absence.
            stdout = p.stdout or b""
            stderr = p.stderr or b""
            missing = (b"No such file or directory" in stderr or
                       (b"No such file or directory" in stdout and
                        stdout.lstrip().startswith(b"cat:")))
            if p.returncode or missing:
                if missing:
                    return None
                raise RuntimeError("adb command read failed: " + stderr.decode("utf-8", errors="replace").strip())
            data = stdout.decode("utf-8-sig")
        else:
            while True:
                try:
                    data = Path(self._path(name)).read_text(encoding="utf-8-sig")
                    break
                except FileNotFoundError:
                    return None
                except PermissionError:
                    # Do not mistake a temporarily locked response for absence.
                    self._remaining()
                    time.sleep(.01)
        return json.loads(data)

    def _post(self, name, request):
        text = json.dumps(request, ensure_ascii=False, allow_nan=False)
        if len(text.encode("utf-8")) > 256 * 1024:
            raise ValueError("Request too large")
        if self.adb:
            with tempfile.TemporaryDirectory() as temp:
                p = Path(temp) / name
                p.write_text(text, encoding="utf-8")
                remote = self._path(name)
                subprocess.run(self.adb + ["push", str(p), remote + ".tmp"], check=True, capture_output=True, timeout=self._remaining())
                subprocess.run(self.adb + ["shell", "mv " + shlex.quote(remote + ".tmp") + " " + shlex.quote(remote)], check=True, capture_output=True, timeout=self._remaining())
        else:
            p = Path(self._path(name))
            temporary = p.with_name(p.name + ".tmp")
            temporary.write_text(text, encoding="utf-8")
            deadline = min(self._deadline, time.monotonic() + 2)
            while True:
                try:
                    os.replace(temporary, p)
                    break
                except PermissionError:
                    # Windows readers can briefly deny replacement. This is
                    # still the initial publication, with the same request id.
                    if time.monotonic() >= deadline:
                        raise
                    time.sleep(.01)

    def _cleanup(self, *names):
        try:
            if self.adb:
                paths = " ".join(shlex.quote(self._path(name)) for name in names)
                subprocess.run(self.adb + ["shell", "rm -f " + paths], capture_output=True, timeout=min(self.timeout, 2))
            else:
                for name in names:
                    Path(self._path(name)).unlink(missing_ok=True)
        except (OSError, subprocess.TimeoutExpired):
            pass  # Best effort, like pal3-play.ps1; never mask the command error.

    def call(self, command, arguments=None):
        self._deadline = time.monotonic() + self.timeout
        request_id = uuid.uuid4().hex
        request_name, response_name = request_id + ".request.json", request_id + ".response.json"
        argument = arguments if isinstance(arguments, str) else json.dumps({} if arguments is None else arguments, ensure_ascii=False, allow_nan=False)
        wire_command = command
        if self.game == "pal4" and not command.startswith("host-"):
            wire_command = "automation"
            argument = json.dumps({"command": command, "arguments": {} if arguments is None else arguments}, ensure_ascii=False, allow_nan=False)
        request = {"command": wire_command, "argument": argument, "game": self.game,
                   "deadlineUtc": (dt.datetime.now(dt.timezone.utc) + dt.timedelta(seconds=self.timeout)).isoformat()}
        try:
            self._post(request_name, request)
            while time.monotonic() < self._deadline:
                response = self._read(response_name)
                if response is not None:
                    if not response.get("ok"):
                        raise RuntimeError(response.get("error", "Server command failed"))
                    return response.get("result")
                if self._read("stopped.json"):
                    raise RuntimeError("This server session has ended")
                time.sleep(.1 if self.adb else .005)
            # Never replay mutations after an indeterminate timeout.
            raise TimeoutError(f"No response for {command}; id={request_id}; inspect server state before retrying")
        finally:
            self._cleanup(request_name, response_name, request_name + ".tmp")

    def pulse(self, count=60):
        if self.info["capabilities"].get("simulatedClock"):
            return self.call("tick", {"count": count})
        time.sleep(.2)
        return self.call("status")


def connection_arguments(parser):
    parser.add_argument("--directory", required=True, help="PAL3-format command root on the host or Android device")
    parser.add_argument("--adb", help="adb executable; omit for local files")
    parser.add_argument("--serial")
    parser.add_argument("--timeout", type=float, default=30)
    parser.add_argument("--game", help="Override the game reported by the server, e.g. pal4 at the GameHost menu")


def connect(args):
    return FileCommandClient(args.directory, adb=args.adb, serial=args.serial, timeout=args.timeout, game=args.game)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    connection_arguments(parser)
    parser.add_argument("command")
    parser.add_argument("arguments", nargs="?", default="{}", help="JSON arguments")
    args = parser.parse_args()
    client = connect(args)
    print(json.dumps({"clientPid": os.getpid(), "server": client.info, "data": client.call(args.command, json.loads(args.arguments))}, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()

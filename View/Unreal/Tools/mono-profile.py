"""Capture a non-Shipping Android Mono session via adb and .NET diagnostics.

Starts a stopped app and stops that test process after capture. No device APKs
or system properties are installed. Use only with a trusted USB test device.
"""
import argparse
from contextlib import ExitStack
import os
from pathlib import Path
import re
import shutil
import socket
import subprocess as sp
import sys
import time
import uuid


def locate(name, directory):
    tool = shutil.which(name, path=str(directory) if directory else None)
    if not tool:
        raise RuntimeError(f"Missing {name}. Install the .NET 10 diagnostics tools and Android platform-tools.")
    return tool


def capture(args, out):
    sdk = os.environ.get("ANDROID_HOME")
    adb = locate("adb", Path(sdk) / "platform-tools" if sdk else None)
    router = locate("dotnet-dsrouter", args.tools)
    trace = locate("dotnet-trace", args.tools)
    # Pin the device for the entire session, including failure cleanup.
    serial = args.serial or sp.check_output([adb, "get-serialno"], text=True, timeout=15).strip()
    target = [adb, "-s", serial]
    package = args.package
    if not re.fullmatch(r"[\w.]+", package) or not re.fullmatch(r"\w+", args.project):
        raise ValueError("Invalid Android package or Unreal project name")

    def run(*cmd, check=True):
        return sp.run([*target, *cmd], check=check, stdout=sp.PIPE, text=True, timeout=15).stdout.strip()

    def pid():
        return run("shell", "pidof", package, check=False).split()

    run("get-state")
    if pid():
        raise RuntimeError(f"Close {package} before profiling. Existing session left running.")
    folder = f"/sdcard/Android/data/{package}/files/UnrealGame/{args.project}/{args.project}/Saved/Profiling"
    marker = folder + "/MonoProfile.port"
    if run("shell", f"test -e {marker} && echo exists", check=False):
        raise RuntimeError(f"Previous profile marker found at {marker}. Check for another capture.")
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = str(sock.getsockname()[1])
    ipc = "mono-" + uuid.uuid4().hex
    if os.name != "nt":
        ipc = "/tmp/" + ipc
    duration = time.strftime("%H:%M:%S", time.gmtime(args.seconds))
    result = out / "mono.nettrace"
    with ExitStack() as cleanup:
        log = cleanup.enter_context((out / "router.log").open("w"))
        process = sp.Popen([router, "server-server", "-ipcs", ipc, "-tcps", "127.0.0.1:" + port,
                            "-rt", "45"], stdout=log, stderr=sp.STDOUT, stdin=sp.DEVNULL)
        cleanup.callback(process.wait, timeout=10)
        cleanup.callback(process.terminate)
        time.sleep(1)
        if process.poll() is not None:
            raise RuntimeError("Router failed to start. See router.log.")
        run("reverse", "--no-rebind", "tcp:" + port, "tcp:" + port)
        cleanup.callback(run, "reverse", "--remove", "tcp:" + port, check=False)
        run("shell", f"mkdir -p {folder} && echo {port} > {marker}")
        cleanup.callback(run, "shell", "rm", "-f", marker, check=False)
        flags = "-MonoProfile" + (" -GameAutomation" if args.automation else "")
        run("shell", f'am start -n {package}/com.epicgames.unreal.SplashActivity --es cmdline "{flags}"')
        for _ in range(80):
            pids = pid()
            if pids:
                break
            time.sleep(.2)
        else:
            raise RuntimeError("Android process did not start")

        def stop_owned():
            if set(pids).intersection(pid()):
                run("shell", "am", "force-stop", package)

        cleanup.callback(stop_owned)
        print("Capturing", package, "to", result, flush=True)
        sp.run([trace, "collect", "--diagnostic-port", ipc + ",connect", "--buffersize", "32",
                "--profile", args.profile, "--duration", duration, "--output", str(result)],
               timeout=args.seconds + 75, check=True)
    if not result.is_file() or result.stat().st_size < 128:
        raise RuntimeError("Empty trace. Check the Mono diagnostic component and router.log.")
    # Report and conversion use the same TraceEvent intermediate file. Run in order.
    for name, flags in (("inclusive", ["--inclusive"]), ("exclusive", [])):
        with (out / (name + ".txt")).open("w", encoding="utf-8") as report:
            sp.run([trace, "report", str(result), "topN", *flags, "--verbose", "-n", "40"],
                   stdout=report, check=True)
    sp.run([trace, "convert", str(result), "--format", "Speedscope"], check=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--serial")
    parser.add_argument("--tools", type=Path, help="Directory with dotnet-trace and dotnet-dsrouter")
    parser.add_argument("--package", default="com.github.rpg3d.dotnetpal.unreal")
    parser.add_argument("--project", default="PalUnreal")
    parser.add_argument("--automation", action="store_true", help="Also enable the UE GameHost file command server")
    parser.add_argument("--seconds", type=int, default=60)
    parser.add_argument("--profile", default="dotnet-sampled-thread-time,dotnet-common")
    parser.add_argument("--output", type=Path, default=Path("Saved/MonoProfiles") / time.strftime("%Y%m%d-%H%M%S"))
    options = parser.parse_args()
    if not 1 <= options.seconds < 86400:
        parser.error("Duration must be between 1 and 86399 seconds")
    try:
        options.output.mkdir(parents=True, exist_ok=False)
        capture(options, options.output.resolve())
    except (OSError, RuntimeError, ValueError, sp.SubprocessError) as error:
        sys.exit(str(error))

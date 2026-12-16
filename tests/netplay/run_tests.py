#!/usr/bin/env python3
"""
Netplay tests: the session layer (xna/Xna/Net*.cs, NetworkSession.cs) on a simulated LAN.

    python tests/netplay/run_tests.py [-k substring] [-v] [--work DIR] [--source DIR] [--no-build]

The XNA layer's network sources, the simulated machines (Simulation.cs) and the tests (Tests.cs) are
compiled with csc against the cil2c corlib, translated to C by cil2c and built with MSVC, so the
tests run the same corlib and runtime as the game. Every test is one process: a crash or a hang fails
only that test. --source tests another copy of xna/Xna (for example an older revision).
No game code or data is used. Needs the .NET 9 SDK, Python 3.8+ and Visual Studio 2022 (C++).
"""
import argparse
import pathlib
import shutil
import subprocess
import sys

HERE = pathlib.Path(__file__).resolve().parent
REPO = HERE.parents[1]
sys.path.insert(0, str(REPO / "tests" / "cil2c"))
import run_tests as cil2c_tests  # noqa: E402


def must(rc_out_err, what):
    rc, out, err = rc_out_err
    if rc != 0:
        print((out + err)[-4000:])
        sys.exit(what + " failed")


def build(work, source):
    cil2c, corlib = cil2c_tests.build_tools(work)
    csc, _ = cil2c_tests.find_sdk()
    env, cl = cil2c_tests.msvc_env()
    objs = cil2c_tests.build_runtime(work, env, cl)
    out = work / "netplay"
    shutil.rmtree(out, ignore_errors=True)
    out.mkdir()
    dll = out / "netplay.dll"
    src = [source / n for n in ("Net.cs", "NetTransport.cs", "NetworkSession.cs", "GamerServices.cs")] + [HERE / "Simulation.cs", HERE / "Tests.cs"]
    must(cil2c_tests.run(["dotnet", str(csc), "-nologo", "-nostdlib", "-noconfig", "-target:exe", "-langversion:12", "-optimize+", "-warn:0",
                          "-runtimemetadataversion:v4.0.30319", f"-r:{corlib}", f"-out:{dll}"] + [str(s) for s in src]), "csc")
    must(cil2c_tests.run(["dotnet", str(cil2c), "-o", str(out / "netplay.c"), str(dll), str(corlib)]), "cil2c")
    must(cil2c_tests.run([cl, "/nologo", "/O2", "/W3", "/std:c11", f"/I{REPO / 'runtime'}", str(out / "netplay.c")] + objs +
                         [f"/Fe{out / 'netplay.exe'}", f"/Fo{out}\\", "/link", "/STACK:8388608"], env=env, cwd=out), "cl")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("-k", dest="filter", default="", help="only tests whose name contains this")
    ap.add_argument("-v", action="store_true", help="print the layer's log")
    ap.add_argument("--work", default=str(HERE / "build"))
    ap.add_argument("--source", default=str(REPO / "xna" / "Xna"))
    ap.add_argument("--no-build", action="store_true")
    ap.add_argument("--timeout", type=int, default=120, help="seconds for one test")
    a = ap.parse_args()
    work = pathlib.Path(a.work).resolve()
    work.mkdir(parents=True, exist_ok=True)
    if not a.no_build:
        build(work, pathlib.Path(a.source).resolve())
    exe = str(work / "netplay" / "netplay.exe")
    names = [n for n in subprocess.run([exe], capture_output=True, text=True).stdout.split() if a.filter in n]
    failed = 0
    for n in names:
        try:
            p = subprocess.run([exe, n] + (["-v"] if a.v else []), capture_output=True, text=True, timeout=a.timeout)
            ok, text = p.returncode == 0, (p.stdout + p.stderr).rstrip()
            if not ok and "FAIL" not in text:
                text += f"\n  FAIL: the process ended with code {p.returncode & 0xFFFFFFFF:#x}"
        except subprocess.TimeoutExpired:
            ok, text = False, "  FAIL: hangs"
        failed += not ok
        print(f"{'PASS' if ok else 'FAIL'}  {n}" + ("\n" + text if text else ""), flush=True)
    print(f"\nnetplay tests: {len(names) - failed}/{len(names)} passed")
    return 1 if failed or not names else 0


if __name__ == "__main__":
    sys.exit(main())

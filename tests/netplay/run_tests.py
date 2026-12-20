#!/usr/bin/env python3
"""
Netplay tests: the session layer (xna/Xna/Net*.cs, NetworkSession.cs) on a simulated LAN.

    python tests/netplay/run_tests.py [-k substring] [-v] [--work DIR] [--source DIR] [--no-build] [--asan] [--mutations] [--relay PATH]

The XNA layer's network sources, the simulated machines (Simulation.cs) and the tests (Tests.cs) are
compiled with csc against the cil2c corlib, translated to C by cil2c and built with MSVC, so the
tests run the same corlib and runtime as the game. The cryptography is the game's, too; test_crypto.c
checks the library against published vectors, and test_celllink.c the thread that handles CellLink's files. Every test is one process: a crash or a hang fails
only that test. --asan builds the program and the runtime with AddressSanitizer, so that memory that is
read or written out of bounds also fails the test. --source tests another copy of xna/Xna (for example an older revision).
--mutations breaks one security check after the other in a copy of the sources; a test must fail each time.
With --relay PATH (the relay.py of CellLink, which is not in this repository) four machines also play
through the real relay on 127.0.0.1, which is stopped and started again meanwhile.
No game code or data is used: RulesTests.cs writes its messages itself. Needs the .NET 9 SDK, Python 3.8+ and Visual Studio 2022 (C++).
"""
import argparse
import importlib.util
import pathlib
import shutil
import subprocess
import sys
import tempfile
import time

HERE = pathlib.Path(__file__).resolve().parent
REPO = HERE.parents[1]
NATIVE = REPO / "xna" / "native"
sys.path.insert(0, str(REPO / "tests" / "cil2c"))
import run_tests as cil2c_tests  # noqa: E402


def must(rc_out_err, what):
    rc, out, err = rc_out_err
    if rc != 0:
        print((out + err)[-4000:])
        sys.exit(what + " failed")


def build(work, source, asan):
    cil2c, corlib = cil2c_tests.build_tools(work)
    csc, _ = cil2c_tests.find_sdk()
    env, cl = cil2c_tests.msvc_env()
    flags = ["/fsanitize=address", "/Zi", f"/Fd{work}\\"] if asan else []
    objs = cil2c_tests.build_runtime(work, env, cl, flags)
    out = work / "netplay"
    shutil.rmtree(out, ignore_errors=True)
    out.mkdir()
    for d in ("clothes", "map/data"):
        (out / "game" / d).mkdir(parents=True)      # RulesTests.cs writes a game's files there
    dll = out / "netplay.dll"
    src = [source / n for n in ("Net.cs", "NetCrypto.cs", "NetTransport.cs", "NetRelay.cs", "NetworkSession.cs", "NetRules.cs", "NetCellLink.cs", "GamerServices.cs")] + [HERE / "Simulation.cs", HERE / "Tests.cs", HERE / "RulesTests.cs", HERE / "JoinTests.cs", HERE / "RelayTests.cs", HERE / "QuickMatchTests.cs"]
    must(cil2c_tests.run(["dotnet", str(csc), "-nologo", "-nostdlib", "-noconfig", "-target:exe", "-langversion:12", "-optimize+", "-warn:0",
                          "-runtimemetadataversion:v4.0.30319", f"-r:{corlib}", f"-out:{dll}"] + [str(s) for s in src]), "csc")
    must(cil2c_tests.run(["dotnet", str(cil2c), "-o", str(out / "netplay.c"), "--include", "xna_crypto.h", "--include", "live_udp.h", str(dll), str(corlib)]), "cil2c")
    must(cil2c_tests.run([cl, "/nologo", "/O2", "/W3", "/std:c11"] + flags + [f"/I{REPO / 'runtime'}", f"/I{HERE}", f"/I{NATIVE}", f"/I{NATIVE / 'monocypher'}", str(out / "netplay.c"), str(HERE / "live_udp.c"),
                          str(NATIVE / "xna_crypto.c"), str(NATIVE / "monocypher" / "monocypher.c")] + objs +
                         [f"/Fe{out / 'netplay.exe'}", f"/Fo{out}\\", "/link", "/STACK:8388608"], env=env, cwd=out), "cl")


    must(cil2c_tests.run([cl, "/nologo", "/O2", "/W3", "/std:c11"] + flags + [f"/I{NATIVE / 'monocypher'}", str(HERE / "test_crypto.c"),
                          str(NATIVE / "monocypher" / "monocypher.c"), f"/Fe{out / 'test_crypto.exe'}", f"/Fo{out}\\"], env=env, cwd=out), "cl (test_crypto)")
    must(cil2c_tests.run([cl, "/nologo", "/O2", "/W3", "/std:c11", "/DCELLLINK_TEST"] + flags + [f"/I{NATIVE}", str(HERE / "test_celllink.c"),
                          str(NATIVE / "xna_celllink.c"), f"/Fe{out / 'test_celllink.exe'}", f"/Fo{out}\\"], env=env, cwd=out), "cl (test_celllink)")


# file, the code of a check, what it becomes, a test that must then fail
MUTATIONS = [
    ("NetCellLink.cs", "s.SessionKey = t.HostKey;", "s.SessionKey = JoinTests.HeardKey ?? t.HostKey;", "ticket_impostor"),
    ("NetCrypto.cs", """            room = Room;
            return NativeCrypto.Equal16(Proof(p.Data), 0, p.Data, JoinProofAt) != 0;""", "            return true;", "ticket_wrong_invite"),
    ("NetCrypto.cs", "h.Invite = NetCrypto.Random(NetCrypto.KeySize)) == null", "h.Invite = new byte[32]) == null", "ticket_wrong_invite"),
    ("NetworkSession.cs", "return invited ? maxGamers : maxGamers - PrivateGamerSlots;", "return maxGamers;", "ticket_private_slots"),
    ("NetworkSession.cs", "return invited ? maxGamers : maxGamers - PrivateGamerSlots;", "return maxGamers;", "ticket_into_a_private_game"),
    ("NetworkSession.cs", "if (roster.Count < SlotsFor(c.Invited))", "if (roster.Count < maxGamers)", "ticket_private_slots"),
    ("NetworkSession.cs", "bool used = usedTokens.Has(token);", "bool used = false;", "ticket_join_copied"),
    ("NetworkSession.cs", "hosting.Invited ? usedByInvited : usedByAnybody", "usedByAnybody", "ticket_join_copied"),
    ("NetCrypto.cs", "base.Wipe(); NativeCrypto.Wipe(Invite);", "base.Wipe();", "ticket_secrets"),
    ("NetCellLink.cs", "if (taken[i] == t.Id)", "if (false)", "ticket_repeated"),
    ("NetCellLink.cs", "return any != 0;", "return true;", "ticket_malformed"),
    ("NetworkSession.cs", " || (NetRelay.IsMember(p.Ip) && !hosting.Invited)", "", "ticket_through_a_relay"),
    ("NetCellLink.cs", "if (answers != id) return null;", "", "quickmatch_celllink_bad_answers"),
    ("NetCellLink.cs", "if (unused[i] == t.Id)", "if (false)", "quickmatch_celllink_late_ticket"),
    ("NetCellLink.cs", "if (waiting != null && searchId == 0) Invite();", "if (waiting != null) Invite();", "quickmatch_celllink_invitation_meanwhile"),
]


def mutations(work, source):
    bad = 0
    for i, (name, old, new, test) in enumerate(MUTATIONS):
        copy = work / "mutant"
        shutil.rmtree(copy, ignore_errors=True)
        shutil.copytree(source, copy, ignore=shutil.ignore_patterns("bin", "obj"))
        text = (copy / name).read_text(encoding="utf-8")
        if text.count(old) != 1:
            sys.exit(f"mutation {i + 1}: the check is not in {name} once: {old}")
        (copy / name).write_text(text.replace(old, new), encoding="utf-8")
        build(work, copy, False)
        rc = run(work, test, 120, None, False)
        noticed = rc == 1
        bad += not noticed
        print(f"{'noticed' if noticed else 'NOT NOTICED'}: {name}: {' '.join(new.split())}\n", flush=True)
    shutil.rmtree(work / "mutant", ignore_errors=True)
    print(f"mutations: {len(MUTATIONS) - bad}/{len(MUTATIONS)} noticed")
    return 1 if bad else 0


NATIVE_TESTS = {"crypto_library_vectors": "test_crypto.exe", "celllink_files": "test_celllink.exe"}


def run(work, name_part, timeout, env, verbose):
    exe = str(work / "netplay" / "netplay.exe")
    names = [n for n in subprocess.run([exe], capture_output=True, text=True, env=env).stdout.split() + list(NATIVE_TESTS) if name_part in n]
    failed = 0
    for n in names:
        cmd = [str(work / "netplay" / NATIVE_TESTS[n])] if n in NATIVE_TESTS else [exe, n]
        try:
            p = subprocess.run(cmd + (["-v"] if verbose else []), capture_output=True, text=True, errors="replace", timeout=timeout, env=env, cwd=work / "netplay")
            ok, text = p.returncode == 0, (p.stdout + p.stderr).rstrip()
            if not ok and "FAIL" not in text:
                text += f"\n  FAIL: the process ended with code {p.returncode & 0xFFFFFFFF:#x}"
        except subprocess.TimeoutExpired:
            ok, text = False, "  FAIL: hangs"
        failed += not ok
        print(f"{'PASS' if ok else 'FAIL'}  {n}" + ("\n" + text if text else ""), flush=True)
    print(f"\nnetplay tests: {len(names) - failed}/{len(names)} passed")
    return 1 if failed else 0 if names else 2


def play_through_relay(exe, relay_py, env):
    """The game's code and the real relay: (passed, output)."""
    spec = importlib.util.spec_from_file_location("relay", relay_py)
    relay = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(relay)
    with tempfile.TemporaryDirectory() as data:
        server = relay.Server(port=0, admin_port=0, data_dir=data).start()
        try:
            admin = relay.Admin(server.admin_port, pathlib.Path(data) / "relay_admin.key")
            host = admin.create()
            values = [host["relay"]] + [admin.add(host["room"])["relay"] for _ in range(3)]
            p = subprocess.Popen([exe, "live"] + values, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, env=env)
            before = []
            while p.poll() is None and not (before and all(m["passed"] > 300 for m in before)):      # some seconds of play
                time.sleep(0.2)
                before = admin.status()["rooms"][0]["members"]
            port, admin_port = server.port, server.admin_port
            server.stop()
            time.sleep(1)
            server = relay.Server(port=port, admin_port=admin_port, data_dir=data).start()
            out = p.communicate(timeout=150)[0].replace("\r", "")
            after = admin.status()["rooms"][0]["members"]
            out += (f"  the relay passed {sum(m['passed'] for m in before)} packets before and {sum(m['passed'] for m in after)}"
                    f" after its restart, and refused {sum(m['refused'] for m in before + after)}")
            return p.returncode == 0 and all(m["connected"] and m["passed"] for m in before + after), out
        finally:
            server.stop()


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("-k", dest="filter", default="", help="only tests whose name contains this")
    ap.add_argument("-v", action="store_true", help="print the layer's log")
    ap.add_argument("--work", default=str(HERE / "build"))
    ap.add_argument("--source", default=str(REPO / "xna" / "Xna"))
    ap.add_argument("--no-build", action="store_true")
    ap.add_argument("--asan", action="store_true", help="with AddressSanitizer (use another --work)")
    ap.add_argument("--mutations", action="store_true", help="check that the tests notice a broken security check")
    ap.add_argument("--timeout", type=int, default=120, help="seconds for one test")
    ap.add_argument("--relay", help="path of CellLink's relay.py: also play through the real one")
    a = ap.parse_args()
    work = pathlib.Path(a.work).resolve()
    work.mkdir(parents=True, exist_ok=True)
    if a.mutations:
        return mutations(work, pathlib.Path(a.source).resolve())
    if not a.no_build:
        build(work, pathlib.Path(a.source).resolve(), a.asan)
    env = cil2c_tests.msvc_env()[0] if a.asan else None      # the sanitizer's DLL is in the compiler's folder
    failed = run(work, a.filter, a.timeout, env, a.v)
    if a.relay and a.filter in "relay_live":
        exe = str(work / "netplay" / "netplay.exe")
        ok, text = play_through_relay(exe, pathlib.Path(a.relay).resolve(), env)
        print(f"{'PASS' if ok else 'FAIL'}  relay_live\n{text}", flush=True)
        failed = failed or not ok
    return int(bool(failed))


if __name__ == "__main__":
    sys.exit(main())

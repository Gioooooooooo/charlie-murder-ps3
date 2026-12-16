#!/usr/bin/env python3
"""rpcs3-mcp: lets an AI agent on another machine run RPCS3 on this one, over the LAN.

An MCP server (streamable HTTP) for offloading PS3 test runs to a second computer: the agent
copies a game or .pkg over, launches RPCS3 with a config, takes screenshots, reads the logs
and the game's own files, and stops it again.

    python rpcs3_mcp.py --port 8765            # token from RPCS3_MCP_TOKEN or the token file

Every request needs "Authorization: Bearer <token>". Files are only read or written inside
RPCS3's own folders and this server's downloads folder. Linux first (Arch), also runs on
Windows for testing.
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import os
import platform
import secrets
import shutil
import signal
import subprocess
import sys
import tempfile
import time
import urllib.request
from pathlib import Path

from mcp.server.fastmcp import FastMCP, Image

IS_WIN = os.name == "nt"
HOME = Path.home()
STATE = Path(os.environ.get("XDG_STATE_HOME", HOME / ".local/state")) / "rpcs3-mcp"
DOWNLOADS = STATE / "downloads"
TOKEN_FILE = Path(os.environ.get("XDG_CONFIG_HOME", HOME / ".config")) / "rpcs3-mcp" / "token"

mcp = FastMCP("rpcs3-remote", stateless_http=True, json_response=True)
_proc: subprocess.Popen | None = None
_proc_log: Path | None = None


# --------------------------------------------------------------------------- finding RPCS3

def rpcs3_command() -> list[str]:
    """The command that starts RPCS3: $RPCS3_BIN, then PATH, AppImages, Flatpak."""
    env = os.environ.get("RPCS3_BIN")
    if env:
        return env.split("|") if "|" in env else [env]
    for name in ("rpcs3", "rpcs3.exe"):
        p = shutil.which(name)
        if p:
            return [p]
    for d in (HOME / "Applications", HOME / "Downloads", HOME / "AppImages", HOME / ".local/bin",
              HOME / "Desktop" / "rpcs3"):
        if d.is_dir():
            for f in sorted(d.glob("*")):
                n = f.name.lower()
                if n.startswith("rpcs3") and (n.endswith(".appimage") or n == "rpcs3.exe"):
                    return [str(f)]
    if shutil.which("flatpak"):
        r = subprocess.run(["flatpak", "info", "net.rpcs3.RPCS3"], capture_output=True)
        if r.returncode == 0:
            return ["flatpak", "run", "net.rpcs3.RPCS3"]
    raise RuntimeError("RPCS3 not found: install it (AUR rpcs3-bin, Flatpak net.rpcs3.RPCS3 or the "
                       "AppImage in ~/Applications) or set RPCS3_BIN")


def rpcs3_home() -> Path:
    """RPCS3's data folder (dev_hdd0, logs, config)."""
    env = os.environ.get("RPCS3_HOME")
    if env:
        return Path(env)
    cands = [HOME / ".config/rpcs3",
             HOME / ".var/app/net.rpcs3.RPCS3/config/rpcs3"]
    if IS_WIN:
        try:
            cands.insert(0, Path(rpcs3_command()[0]).parent)
        except RuntimeError:
            pass
    for c in cands:
        if (c / "dev_hdd0").is_dir() or (c / "config.yml").is_file() or (c / "config").is_dir():
            return c
    return cands[0]


def logs_dir() -> Path:
    h = rpcs3_home()
    for c in (h / "log", h / "logs", HOME / ".cache/rpcs3", HOME / ".var/app/net.rpcs3.RPCS3/cache/rpcs3"):
        if (c / "RPCS3.log").is_file() or (c / "TTY.log").is_file():
            return c
    return h


def game_dir() -> Path:
    return rpcs3_home() / "dev_hdd0" / "game"


def _inside(path: Path, *roots: Path) -> Path:
    """Resolve path and refuse anything outside the allowed roots."""
    p = path.expanduser().resolve()
    for r in roots:
        r = r.resolve()
        if p == r or r in p.parents:
            return p
    raise ValueError(f"{p} is outside the folders this server may touch "
                     f"({', '.join(str(r) for r in roots)})")


def _allowed() -> tuple[Path, ...]:
    return (rpcs3_home(), DOWNLOADS, logs_dir())


def _running() -> bool:
    return _proc is not None and _proc.poll() is None


# --------------------------------------------------------------------------- tools

@mcp.tool()
def status() -> dict:
    """This machine and RPCS3: hostname, CPU, RAM, GPU, RPCS3 path and data folder, whether
    a run started by this server is going, and free disk space."""
    info: dict = {"host": platform.node(), "os": platform.platform(), "cpu": platform.processor(),
                  "cpus": os.cpu_count()}
    try:
        info["cpu"] = next(l.split(":", 1)[1].strip() for l in open("/proc/cpuinfo")
                           if l.startswith("model name"))
        mem = {l.split(":")[0]: int(l.split()[1]) for l in open("/proc/meminfo")}
        info["ram_gb"] = round(mem["MemTotal"] / 1048576, 1)
        info["ram_free_gb"] = round(mem["MemAvailable"] / 1048576, 1)
    except (OSError, StopIteration, KeyError):
        pass
    if shutil.which("lspci"):
        r = subprocess.run(["lspci"], capture_output=True, text=True)
        info["gpu"] = [l.split(": ", 1)[1] for l in r.stdout.splitlines()
                       if "VGA" in l or "3D controller" in l]
    try:
        info["rpcs3"] = rpcs3_command()
    except RuntimeError as e:
        info["rpcs3"] = str(e)
    info["rpcs3_home"] = str(rpcs3_home())
    info["running"] = _running()
    if _proc is not None:
        info["pid"] = _proc.pid
        info["exit_code"] = _proc.poll()
    du = shutil.disk_usage(rpcs3_home() if rpcs3_home().exists() else HOME)
    info["disk_free_gb"] = round(du.free / 1e9, 1)
    return info


@mcp.tool()
def list_games() -> list[dict]:
    """Game folders installed in RPCS3's dev_hdd0/game, with their size and whether they have
    an EBOOT.BIN."""
    out = []
    g = game_dir()
    if not g.is_dir():
        return out
    for d in sorted(g.iterdir()):
        if d.is_dir():
            eboot = d / "USRDIR" / "EBOOT.BIN"
            out.append({"id": d.name, "eboot": eboot.is_file(),
                        "eboot_mtime": time.ctime(eboot.stat().st_mtime) if eboot.is_file() else None})
    return out


@mcp.tool()
def download(url: str, filename: str, sha256: str = "") -> dict:
    """Download a file (a .pkg, a .zip of a game folder, an EBOOT.BIN...) from an http(s) URL,
    for example one served by `python -m http.server` on the agent's machine, into this
    server's downloads folder. Give sha256 to have it checked."""
    name = Path(filename).name
    if not name or name in (".", ".."):
        raise ValueError("bad filename")
    DOWNLOADS.mkdir(parents=True, exist_ok=True)
    dest = DOWNLOADS / name
    tmp = dest.with_suffix(dest.suffix + ".part")
    h = hashlib.sha256()
    n = 0
    t0 = time.time()
    with urllib.request.urlopen(url, timeout=60) as r, open(tmp, "wb") as f:
        while chunk := r.read(1 << 20):
            f.write(chunk)
            h.update(chunk)
            n += len(chunk)
    if sha256 and h.hexdigest().lower() != sha256.lower():
        tmp.unlink()
        raise ValueError(f"sha256 mismatch: got {h.hexdigest()}")
    tmp.replace(dest)
    return {"path": str(dest), "bytes": n, "sha256": h.hexdigest(),
            "seconds": round(time.time() - t0, 1)}


@mcp.tool()
def install_pkg(path: str) -> dict:
    """Install a .pkg (from the downloads folder) into RPCS3 with `rpcs3 --installpkg`."""
    p = _inside(Path(path), DOWNLOADS)
    r = subprocess.run(rpcs3_command() + ["--installpkg", str(p)], capture_output=True, text=True,
                       timeout=3600)
    return {"returncode": r.returncode, "output": (r.stdout + r.stderr)[-3000:],
            "games": [g["id"] for g in list_games()]}


@mcp.tool()
def install_game_zip(path: str, game_id: str) -> dict:
    """Unpack a .zip of a game folder (from the downloads folder) into dev_hdd0/game/<game_id>.
    The zip may contain the folder itself or its contents (PARAM.SFO, USRDIR/...)."""
    import zipfile
    p = _inside(Path(path), DOWNLOADS)
    if not game_id.isalnum():
        raise ValueError("game_id must be letters and digits, e.g. CMUR00001")
    dest = game_dir() / game_id
    dest.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(p) as z:
        names = z.namelist()
        strip = game_id + "/" if all(n.startswith(game_id + "/") for n in names) else ""
        count = 0
        for info in z.infolist():
            rel = info.filename[len(strip):]
            if not rel or info.is_dir():
                continue
            target = _inside(dest / rel, dest)
            target.parent.mkdir(parents=True, exist_ok=True)
            with z.open(info) as src, open(target, "wb") as out:
                shutil.copyfileobj(src, out, 1 << 20)
            count += 1
    return {"game": str(dest), "files": count}


@mcp.tool()
def launch(game: str, config_yml: str = "", no_gui: bool = True, extra_args: list[str] | None = None) -> dict:
    """Start RPCS3 on a game: a game id in dev_hdd0/game (boots USRDIR/EBOOT.BIN) or a path to
    an EBOOT.BIN/.self inside RPCS3's folders or the downloads folder. config_yml: optional
    custom config text (YAML, as in RPCS3's custom configs) passed with --config. Stops a run
    this server started earlier."""
    global _proc, _proc_log
    stop()
    if (game_dir() / game).is_dir():
        target = game_dir() / game / "USRDIR" / "EBOOT.BIN"
    else:
        target = _inside(Path(game), *_allowed())
    if not target.is_file():
        raise FileNotFoundError(target)
    cmd = rpcs3_command()
    if no_gui:
        cmd.append("--no-gui")
    if config_yml.strip():
        STATE.mkdir(parents=True, exist_ok=True)
        cfg = STATE / "launch-config.yml"
        cfg.write_text(config_yml, encoding="utf-8")
        cmd += ["--config", str(cfg)]
    cmd += list(extra_args or [])
    cmd.append(str(target))
    STATE.mkdir(parents=True, exist_ok=True)
    _proc_log = STATE / "rpcs3-stdout.log"
    log = open(_proc_log, "wb")
    kw = {"creationflags": subprocess.CREATE_NEW_PROCESS_GROUP} if IS_WIN else {"start_new_session": True}
    _proc = subprocess.Popen(cmd, stdout=log, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL, **kw)
    time.sleep(2)
    return {"pid": _proc.pid, "command": cmd, "running": _running(), "exit_code": _proc.poll()}


@mcp.tool()
def stop() -> dict:
    """Stop the RPCS3 run this server started (SIGTERM, then SIGKILL after 10 s)."""
    global _proc
    if not _running():
        return {"stopped": False, "reason": "no run started by this server is going"}
    if IS_WIN:
        subprocess.run(["taskkill", "/T", "/F", "/PID", str(_proc.pid)], capture_output=True)
    else:
        os.killpg(_proc.pid, signal.SIGTERM)
        try:
            _proc.wait(10)
        except subprocess.TimeoutExpired:
            os.killpg(_proc.pid, signal.SIGKILL)
    _proc.wait(10)
    return {"stopped": True, "exit_code": _proc.returncode}


@mcp.tool()
def screenshot() -> Image:
    """A screenshot of this machine's screen (where RPCS3's window is), as PNG. Uses the first
    tool that works: grim, spectacle, gnome-screenshot, scrot, ImageMagick import."""
    out = Path(tempfile.gettempdir()) / f"rpcs3-mcp-{os.getpid()}.png"
    out.unlink(missing_ok=True)
    if IS_WIN:
        ps = ("Add-Type -AssemblyName System.Windows.Forms,System.Drawing;"
              "$b=[System.Windows.Forms.SystemInformation]::VirtualScreen;"
              "$i=New-Object System.Drawing.Bitmap $b.Width,$b.Height;"
              "$g=[System.Drawing.Graphics]::FromImage($i);$g.CopyFromScreen($b.Left,$b.Top,0,0,$i.Size);"
              f"$i.Save('{out}')")
        tries = [["powershell", "-NoProfile", "-Command", ps]]
    else:
        tries = [["grim", str(out)], ["spectacle", "-b", "-n", "-f", "-o", str(out)],
                 ["gnome-screenshot", "-f", str(out)], ["scrot", "-o", str(out)],
                 ["import", "-window", "root", str(out)]]
    errors = []
    for cmd in tries:
        if not shutil.which(cmd[0]):
            continue
        r = subprocess.run(cmd, capture_output=True, text=True, timeout=30)
        if out.is_file() and out.stat().st_size > 0:
            data = out.read_bytes()
            out.unlink()
            return Image(data=data, format="png")
        errors.append(f"{cmd[0]}: {r.returncode} {r.stderr.strip()[:200]}")
    raise RuntimeError("no screenshot tool worked; install grim (Wayland/wlroots), spectacle (KDE) "
                       "or scrot (X11). Tried: " + "; ".join(errors or ["none installed"]))


@mcp.tool()
def read_log(which: str = "TTY", tail_lines: int = 200, grep: str = "") -> str:
    """The end of an RPCS3 log: TTY (the game's own printf output), RPCS3 (the emulator log) or
    stdout (RPCS3's console output for the run this server started). grep: keep only lines
    containing this text."""
    if which.lower() == "stdout":
        p = _proc_log
    else:
        p = logs_dir() / ("TTY.log" if which.upper() == "TTY" else "RPCS3.log")
    if p is None or not p.is_file():
        raise FileNotFoundError(f"no {which} log at {p}")
    lines = p.read_text(encoding="utf-8", errors="replace").splitlines()
    if grep:
        lines = [l for l in lines if grep in l]
    return "\n".join(lines[-max(1, min(tail_lines, 5000)):])


@mcp.tool()
def read_file(path: str, max_bytes: int = 200000) -> str:
    """Read a text file inside RPCS3's folders, e.g. dev_hdd0/game/CMUR00001/USRDIR/cm_log.txt
    (relative paths are taken from RPCS3's data folder)."""
    p = Path(path)
    p = _inside(p if p.is_absolute() else rpcs3_home() / p, *_allowed())
    data = p.read_bytes()
    return data[-max_bytes:].decode("utf-8", errors="replace")


@mcp.tool()
def write_file(path: str, text: str = "", base64_data: str = "") -> dict:
    """Write a file inside RPCS3's folders (e.g. a game's USRDIR/cm_autotest.txt), from text or
    base64. Relative paths are taken from RPCS3's data folder."""
    p = Path(path)
    p = _inside(p if p.is_absolute() else rpcs3_home() / p, *_allowed())
    p.parent.mkdir(parents=True, exist_ok=True)
    data = base64.b64decode(base64_data) if base64_data else text.encode("utf-8")
    p.write_bytes(data)
    return {"path": str(p), "bytes": len(data)}


@mcp.tool()
def list_files(path: str = "dev_hdd0/game") -> list[str]:
    """List a folder inside RPCS3's folders (relative to its data folder)."""
    p = Path(path)
    p = _inside(p if p.is_absolute() else rpcs3_home() / p, *_allowed())
    return [f"{'d' if c.is_dir() else 'f'} {c.stat().st_size:>12} {c.name}" for c in sorted(p.iterdir())]


# --------------------------------------------------------------------------- serving

def load_token(create: bool) -> str:
    tok = os.environ.get("RPCS3_MCP_TOKEN", "").strip()
    if tok:
        return tok
    if TOKEN_FILE.is_file():
        return TOKEN_FILE.read_text().strip()
    if not create:
        raise SystemExit(f"no token: set RPCS3_MCP_TOKEN or create {TOKEN_FILE}")
    TOKEN_FILE.parent.mkdir(parents=True, exist_ok=True)
    tok = secrets.token_urlsafe(32)
    TOKEN_FILE.write_text(tok + "\n")
    if not IS_WIN:
        TOKEN_FILE.chmod(0o600)
    return tok


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--host", default="0.0.0.0")
    ap.add_argument("--port", type=int, default=8765)
    ap.add_argument("--print-token", action="store_true", help="print the token (creating it) and exit")
    a = ap.parse_args()
    token = load_token(create=True)
    if a.print_token:
        print(token)
        return

    import uvicorn
    app = mcp.streamable_http_app()
    expected = f"Bearer {token}".encode()

    async def guarded(scope, receive, send):
        if scope["type"] == "http":
            auth = dict(scope.get("headers") or []).get(b"authorization", b"")
            if not secrets.compare_digest(auth, expected):
                await send({"type": "http.response.start", "status": 401,
                            "headers": [(b"content-type", b"text/plain")]})
                await send({"type": "http.response.body", "body": b"unauthorized\n"})
                return
        await app(scope, receive, send)

    print(f"rpcs3-mcp on http://{a.host}:{a.port}/mcp  (RPCS3 data: {rpcs3_home()})", flush=True)
    uvicorn.run(guarded, host=a.host, port=a.port, log_level="warning", lifespan="on")


if __name__ == "__main__":
    main()

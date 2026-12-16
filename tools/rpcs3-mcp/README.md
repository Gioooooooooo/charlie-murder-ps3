# rpcs3-mcp: run RPCS3 on another computer from an AI agent

An [MCP](https://modelcontextprotocol.io) server for offloading RPCS3 test runs to a second
computer on the LAN. An agent such as Claude Code, running on the development PC, connects to
it over HTTP and can:

| Tool | What it does |
| --- | --- |
| `status` | host, CPU, RAM, GPU, where RPCS3 is, whether a run is going, free disk |
| `list_games` | the game folders in RPCS3's `dev_hdd0/game` |
| `download` | fetch a `.pkg`, a zipped game folder or an `EBOOT.BIN` from a URL (e.g. `python -m http.server` on the agent's PC), with an optional SHA-256 check |
| `install_pkg` / `install_game_zip` | install it into RPCS3 |
| `launch` / `stop` | boot a game id or an `EBOOT.BIN`, optionally with a custom config YAML; stop it again |
| `screenshot` | the screen, as an image the agent can see |
| `read_log` | the end of RPCS3's `TTY.log` (the game's printf output), `RPCS3.log`, or the run's console output |
| `read_file` / `write_file` / `list_files` | files inside RPCS3's folders, e.g. a game's `USRDIR/cm_log.txt` or `cm_autotest.txt` |

Every request needs the server's token (`Authorization: Bearer ...`). File access is limited to
RPCS3's own folders and the server's downloads folder.

## Install (Arch Linux)

On the laptop that will run RPCS3, from a terminal inside the desktop session:

```bash
yay -S rpcs3-bin            # or the RPCS3 AppImage in ~/Applications, or Flatpak net.rpcs3.RPCS3
mkdir -p ~/rpcs3-mcp && cd ~/rpcs3-mcp
curl -fsSL -O https://raw.githubusercontent.com/Gioooooooooo/charlie-murder-ps3/main/tools/rpcs3-mcp/rpcs3_mcp.py \
           -O https://raw.githubusercontent.com/Gioooooooooo/charlie-murder-ps3/main/tools/rpcs3-mcp/install.sh
bash install.sh
```

The installer sets up a Python venv, a systemd user service (`rpcs3-mcp`, port 8765) that
starts at login, opens the port in `ufw`/`firewalld` if one is running, and prints the line to
run on the agent's computer:

```bash
claude mcp add --transport http rpcs3-<host> http://<laptop ip>:8765/mcp --header "Authorization: Bearer <token>"
```

RPCS3 also needs the PS3 system software installed once (*File > Install Firmware*), as on any
machine.

## Notes

* Settings by environment variable: `RPCS3_BIN` (the command, e.g. a specific AppImage),
  `RPCS3_HOME` (RPCS3's data folder if not `~/.config/rpcs3`), `RPCS3_MCP_TOKEN`.
* Logs: `journalctl --user -u rpcs3-mcp`. Uninstall: `systemctl --user disable --now rpcs3-mcp`
  and delete `~/.local/share/rpcs3-mcp`, `~/.config/rpcs3-mcp` and
  `~/.config/autostart/rpcs3-mcp-env.desktop`.
* It is meant for a home LAN: plain HTTP, one shared token. Don't forward the port to the
  internet.

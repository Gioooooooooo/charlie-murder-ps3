#!/usr/bin/env bash
# Installs rpcs3-mcp on this Linux machine (Arch first) as a systemd user service.
#   bash install.sh [port]
# Run it as your normal user, from inside your desktop session (it needs the display to show
# RPCS3's window and take screenshots).
set -euo pipefail
PORT="${1:-8765}"
HERE="$(cd "$(dirname "$0")" && pwd)"
APP="$HOME/.local/share/rpcs3-mcp"
UNIT="$HOME/.config/systemd/user/rpcs3-mcp.service"

if command -v pacman >/dev/null; then
  need=()
  command -v python3 >/dev/null || need+=(python)
  # a screenshot tool for X11 and for Wayland
  command -v scrot >/dev/null || need+=(scrot)
  command -v grim >/dev/null || need+=(grim)
  command -v lspci >/dev/null || need+=(pciutils)
  if ((${#need[@]})); then
    echo "Installing: ${need[*]}"
    sudo pacman -S --needed --noconfirm "${need[@]}"
  fi
fi

mkdir -p "$APP"
python3 -m venv "$APP/venv"
"$APP/venv/bin/pip" install -q --upgrade pip
"$APP/venv/bin/pip" install -q "mcp>=1.20,<2" "uvicorn>=0.30"
install -m 755 "$HERE/rpcs3_mcp.py" "$APP/rpcs3_mcp.py"
TOKEN="$("$APP/venv/bin/python" "$APP/rpcs3_mcp.py" --print-token)"

mkdir -p "$(dirname "$UNIT")"
cat > "$UNIT" <<EOF
[Unit]
Description=rpcs3-mcp: remote control of RPCS3 for AI agents on the LAN
After=graphical-session.target

[Service]
ExecStart=$APP/venv/bin/python $APP/rpcs3_mcp.py --port $PORT
Restart=on-failure
RestartSec=3

[Install]
WantedBy=default.target
EOF

# The service needs the desktop session's display variables to open RPCS3's window.
systemctl --user import-environment DISPLAY WAYLAND_DISPLAY XAUTHORITY XDG_RUNTIME_DIR \
  XDG_CURRENT_DESKTOP DBUS_SESSION_BUS_ADDRESS 2>/dev/null || true
mkdir -p "$HOME/.config/autostart"
cat > "$HOME/.config/autostart/rpcs3-mcp-env.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=rpcs3-mcp display hand-off
Exec=sh -c 'systemctl --user import-environment DISPLAY WAYLAND_DISPLAY XAUTHORITY XDG_RUNTIME_DIR XDG_CURRENT_DESKTOP DBUS_SESSION_BUS_ADDRESS; systemctl --user restart rpcs3-mcp'
X-GNOME-Autostart-enabled=true
NoDisplay=true
EOF
systemctl --user daemon-reload
systemctl --user enable --now rpcs3-mcp
systemctl --user restart rpcs3-mcp

# Open the port if a firewall is running.
if command -v ufw >/dev/null && sudo ufw status | grep -q active; then
  sudo ufw allow from 192.168.0.0/16 to any port "$PORT" proto tcp
elif command -v firewall-cmd >/dev/null && sudo firewall-cmd --state >/dev/null 2>&1; then
  sudo firewall-cmd --add-port="$PORT/tcp" --permanent && sudo firewall-cmd --reload
fi

sleep 2
IP="$(ip -4 route get 1.1.1.1 2>/dev/null | awk '{for(i=1;i<NF;i++) if($i=="src") print $(i+1)}')"
systemctl --user --no-pager --lines=3 status rpcs3-mcp || true
command -v rpcs3 >/dev/null || flatpak info net.rpcs3.RPCS3 >/dev/null 2>&1 || ls ~/Applications/rpcs3*.AppImage >/dev/null 2>&1 \
  || echo "NOTE: RPCS3 not found yet. Install it: yay -S rpcs3-bin  (or the AppImage in ~/Applications)"
cat <<EOF

rpcs3-mcp is running on http://$IP:$PORT/mcp
On the computer with the AI agent (Claude Code), add it with:

  claude mcp add --transport http rpcs3-$(hostname) http://$IP:$PORT/mcp --header "Authorization: Bearer $TOKEN"

The token is in ~/.config/rpcs3-mcp/token. Anyone with it can run RPCS3 and read/write
RPCS3's folders on this machine, so keep it private.
EOF

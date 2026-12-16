#!/usr/bin/env bash
# rvp-worker unter Linux als systemd-Benutzerdienst (kein root). Aktionen: install <Binärdatei> | update <Binärdatei> | start | stop | uninstall | benchmark
# Das Geheimnis liegt im Secret Service (secret-tool), sonst in einer Datei mit Modus 0600 im Konfigurationsverzeichnis.
set -euo pipefail
bin_dir="${XDG_DATA_HOME:-$HOME/.local/share}/rvp-worker/bin"
bin="$bin_dir/rvp-worker"
unit_dir="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user"
unit="$unit_dir/rvp-worker.service"

copy_binary() {
  [ -f "${1:-}" ] || { echo "Bitte den Pfad zur Datei rvp-worker angeben." >&2; exit 2; }
  mkdir -p "$bin_dir"; install -m 755 "$1" "$bin"
}
write_unit() {
  mkdir -p "$unit_dir"
  cat > "$unit" <<UNIT
[Unit]
Description=retroVideoPortal Transcoder-Worker
After=network-online.target
Wants=network-online.target

[Service]
ExecStart=$bin run --notify
Restart=on-failure
RestartSec=10
# Eingeschränkte Rechte
NoNewPrivileges=yes
PrivateTmp=yes
ProtectSystem=strict
ProtectHome=read-only
ReadWritePaths=%h/.config/rvp-worker %h/.local/share/rvp-worker
Nice=10

[Install]
WantedBy=default.target
UNIT
  systemctl --user daemon-reload
}

case "${1:-}" in
  install) copy_binary "${2:-}"; write_unit; systemctl --user enable rvp-worker.service
           echo "Installiert. Jetzt: $bin register --portal https://... --worker-id ... ; danach: $0 start"
           echo "Damit der Dienst ohne Anmeldung läuft: sudo loginctl enable-linger $USER (einmalig, braucht Administratorrechte)" ;;
  install-tray)
    # Nur mit grafischer Oberfläche: Autostart-Eintrag für das Statusleisten-Programm (führt den Worker selbst aus).
    [ -f "${2:-}" ] || { echo "Bitte den Pfad zur Datei rvp-worker-tray angeben." >&2; exit 2; }
    mkdir -p "$bin_dir" "${XDG_CONFIG_HOME:-$HOME/.config}/autostart"; install -m 755 "$2" "$bin_dir/rvp-worker-tray"
    printf '[Desktop Entry]\nType=Application\nName=rvp-worker\nExec="%s"\nTerminal=false\n' "$bin_dir/rvp-worker-tray" > "${XDG_CONFIG_HOME:-$HOME/.config}/autostart/rvp-worker-tray.desktop"
    echo "Startet bei der nächsten Anmeldung. Nicht zusammen mit dem systemd-Dienst nötig." ;;
  update)  systemctl --user stop rvp-worker.service || true; copy_binary "${2:-}"; systemctl --user start rvp-worker.service; echo "Aktualisiert und gestartet." ;;
  start)   systemctl --user start rvp-worker.service; echo "Gestartet. Protokoll: journalctl --user -u rvp-worker -f" ;;
  stop)    systemctl --user stop rvp-worker.service; echo "Gestoppt." ;;
  uninstall) systemctl --user disable --now rvp-worker.service 2>/dev/null || true; rm -f "$unit"; rm -rf "$bin_dir"; systemctl --user daemon-reload
             echo "Entfernt. Zum Löschen von Konfiguration und Schlüssel vorher '$bin unregister' ausführen." ;;
  benchmark) "$bin" benchmark --jobs 1,2,4 --report ;;
  *) echo "Aufruf: $0 install <Binärdatei> | update <Binärdatei> | start | stop | uninstall | benchmark" >&2; exit 2 ;;
esac

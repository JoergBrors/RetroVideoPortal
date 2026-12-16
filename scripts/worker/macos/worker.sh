#!/usr/bin/env bash
# rvp-worker unter macOS (Apple Silicon oder Intel) als launchd-Benutzerdienst. Läuft als normaler Benutzer, nie als root.
# Aktionen: install <Binärdatei> | update <Binärdatei> | start | stop | uninstall | benchmark
# Vorher mit publish.sh bauen (osx-arm64) und mit "rvp-worker register ..." anmelden. Das Geheimnis liegt im Schlüsselbund.
set -euo pipefail
label="net.retrovideoportal.worker"
bin_dir="$HOME/Library/Application Support/rvp-worker/bin"
bin="$bin_dir/rvp-worker"
plist="$HOME/Library/LaunchAgents/$label.plist"
log="$HOME/Library/Logs/rvp-worker.log"
domain="gui/$(id -u)"

copy_binary() {
  [ -f "${1:-}" ] || { echo "Bitte den Pfad zur Datei rvp-worker angeben." >&2; exit 2; }
  mkdir -p "$bin_dir"; cp "$1" "$bin"; chmod 755 "$bin"
  # Eine selbst gebaute, nicht signierte Datei trägt die Quarantäne-Markierung nur, wenn sie heruntergeladen wurde.
  xattr -d com.apple.quarantine "$bin" 2>/dev/null || true
}
program_arguments="<string>$bin</string><string>run</string><string>--notify</string>"
process_type="Background"
write_plist() {
  mkdir -p "$(dirname "$plist")" "$(dirname "$log")"
  cat > "$plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>Label</key><string>$label</string>
  <key>ProgramArguments</key><array>$program_arguments</array>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><true/>
  <key>ProcessType</key><string>$process_type</string>
  <key>StandardOutPath</key><string>$log</string>
  <key>StandardErrorPath</key><string>$log</string>
</dict></plist>
PLIST
  chmod 644 "$plist"
}
stop_worker() { launchctl bootout "$domain/$label" 2>/dev/null || true; }
start_worker() { launchctl bootstrap "$domain" "$plist" 2>/dev/null || true; launchctl kickstart -k "$domain/$label"; }

case "${1:-}" in
  install) copy_binary "${2:-}"; write_plist; echo "Installiert. Jetzt: $bin register --portal https://... --worker-id ... ; danach: $0 start" ;;
  install-tray)
    # Menüleistenprogramm statt Hintergrunddienst; es führt den Worker selbst aus.
    bin="$bin_dir/rvp-worker-tray"; program_arguments="<string>$bin</string>"; process_type="Interactive"
    copy_binary "${2:-}"; write_plist; start_worker; echo "Menüleistenprogramm installiert. Registrierung erfolgt mit rvp-worker register." ;;
  update)  stop_worker; copy_binary "${2:-}"; start_worker; echo "Aktualisiert und gestartet." ;;
  start)   start_worker; echo "Gestartet. Protokoll: $log" ;;
  stop)    stop_worker; echo "Gestoppt." ;;
  uninstall) stop_worker; rm -f "$plist"; rm -rf "$bin_dir"; echo "Entfernt. Zum Löschen von Konfiguration und Schlüssel vorher '$bin unregister' ausführen." ;;
  benchmark) "$bin" benchmark --jobs 1,2,4 --report ;;
  *) echo "Aufruf: $0 install <Binärdatei> | update <Binärdatei> | start | stop | uninstall | benchmark" >&2; exit 2 ;;
esac

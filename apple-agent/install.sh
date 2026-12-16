#!/bin/bash
# Baut und installiert den Agenten im Benutzerkonto (LaunchAgent, kein root).
set -euo pipefail
[ "$(id -u)" -ne 0 ] || { echo "Bitte ohne root ausführen."; exit 1; }
cd "$(dirname "$0")"
swift build -c release
bin="$HOME/Library/Application Support/rvp-apple-agent/bin"
mkdir -p "$bin" "$HOME/Library/LaunchAgents"
cp .build/release/rvp-apple-agent "$bin/"
"$bin/rvp-apple-agent" register
sed "s|__BIN__|$bin/rvp-apple-agent|" launchd/de.retrovideoportal.apple-agent.plist > "$HOME/Library/LaunchAgents/de.retrovideoportal.apple-agent.plist"
./start.sh

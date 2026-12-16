#!/bin/bash
# Entfernt Autostart und Programm. Den Zugang danach im Portal widerrufen.
launchctl bootout "gui/$(id -u)/de.retrovideoportal.apple-agent" 2>/dev/null || true
rm -f "$HOME/Library/LaunchAgents/de.retrovideoportal.apple-agent.plist"
rm -rf "$HOME/Library/Application Support/rvp-apple-agent"
security delete-generic-password -s rvp-apple-agent >/dev/null 2>&1 || true

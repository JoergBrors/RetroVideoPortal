#!/bin/bash
launchctl bootstrap "gui/$(id -u)" "$HOME/Library/LaunchAgents/de.retrovideoportal.apple-agent.plist"

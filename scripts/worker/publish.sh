#!/usr/bin/env bash
# Baut den Worker eigenständig (self-contained, eine Datei) nach artifacts/worker/<RID>.
# Aufruf: ./scripts/worker/publish.sh [RID ...]   (Standard: alle sechs Plattformen)
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
rids=("$@"); [ ${#rids[@]} -gt 0 ] || rids=(linux-x64 linux-arm64 osx-arm64 osx-x64 win-x64 win-arm64)
for rid in "${rids[@]}"; do
  dotnet publish "$root/src/RetroVideoPortal.Transcoder" -c Release -r "$rid" --self-contained true \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o "$root/artifacts/worker/$rid" -m:1 -nodeReuse:false
  dotnet publish "$root/src/RetroVideoPortal.Tray" -c Release -r "$rid" --self-contained true \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o "$root/artifacts/worker/$rid" -m:1 -nodeReuse:false
  ls -l "$root/artifacts/worker/$rid"/rvp-worker* | awk -v r="$rid" '{print r": "$NF" ("$5" Bytes)"}'
done

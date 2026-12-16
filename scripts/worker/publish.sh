#!/usr/bin/env bash
# Baut den Worker eigenständig (self-contained, eine Datei) nach artifacts/worker/<RID>.
# Aufruf: ./scripts/worker/publish.sh [RID ...]   (Standard: alle sechs Plattformen)
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
rids=("$@"); [ ${#rids[@]} -gt 0 ] || rids=(linux-x64 linux-arm64 osx-arm64 osx-x64 win-x64 win-arm64)
for rid in "${rids[@]}"; do
  common=(-c Release -r "$rid" --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
    -p:EnableCompressionInSingleFile=true -p:DebugType=None -m:1 -nodeReuse:false)
  # Erst das Tray, dann in den Agent einbetten: pro System entsteht genau eine Datei.
  dotnet publish "$root/src/RetroVideoPortal.Tray" "${common[@]}" -o "$root/artifacts/tray/$rid"
  tray=$(ls "$root/artifacts/tray/$rid"/rvp-worker-tray* | head -1)
  dotnet publish "$root/src/RetroVideoPortal.Transcoder" "${common[@]}" "-p:EmbedTray=$tray" -o "$root/artifacts/worker/$rid"
  rm -f "$root/artifacts/worker/$rid"/rvp-worker-tray*
  version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/src/RetroVideoPortal.Transcoder/RetroVideoPortal.Transcoder.csproj")
  commit=$(git -C "$root" rev-parse --short=7 HEAD 2>/dev/null || true)
  echo "$version${commit:+-}$commit" | tr - + > "$root/artifacts/worker/$rid/version.txt"
  ls -l "$root/artifacts/worker/$rid"/rvp-worker* | awk -v r="$rid" '{print r": "$NF" ("$5" Bytes)"}'
done

# ADR-027: Apple Silicon als externer Worker

- Status: umgesetzt auf dem Zweig `claude/adoring-feynman-d1rwsz` (nicht zusammengeführt, nicht veröffentlicht)
- Datum: 2026-12-15
- Zusammenhang: [Architektur](../../doc/architecture/distributed-transcoder.md), [Worker](../../doc/worker.md), [ADR-019](ADR-019-konvertierung-und-adaptives-streaming.md)

## Ausgangslage

Ein Mac mit Apple Silicon kann ein schneller Worker sein.

## Entscheidung

Der Worker ist als self-contained `osx-arm64` baubar und nutzt `videotoolbox` nur nach erfolgreicher Test-Kodierung. Es wird nichts über Medien-Engines angenommen; Leistung zeigt nur `rvp-worker benchmark` (synthetisch, 1/2/4 parallele Aufträge). Betrieb als launchd-Benutzer-Agent.

## Folgen und Grenzen

Der macOS-Build, VideoToolbox, Keychain und launchd-Skript wurden hier nicht auf einem Mac ausgeführt.

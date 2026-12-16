# ADR-021: Standard-Worker in Docker

- Status: umgesetzt; am 2026-12-16 auf ausdrücklichen Wunsch nach `main` zusammengeführt (nicht veröffentlicht, kein Azure-Deployment)
- Datum: 2026-12-15
- Zusammenhang: [Architektur](../../doc/architecture/distributed-transcoder.md), [Worker](../../doc/worker.md), [ADR-019](ADR-019-konvertierung-und-adaptives-streaming.md)

## Ausgangslage

`docker compose up -d --build` muss ohne Handarbeit konvertieren.

## Entscheidung

Der Compose-Stack enthält einen Worker (CPU, libx264), der sich über eine Bootstrap-Datei selbst registriert. Identität, Arbeitsdaten und Bootstrap liegen in getrennten Volumes; kein Zugriff auf `portal.db`, Schlüssel oder Azure-Admin-Zugänge; ohne Root, Docker-Socket und offene Ports.

## Folgen und Grenzen

Der Bootstrap-Code liegt im gemeinsamen Volume (nur lesend im Worker). Wer dieses Volume lesen kann, kann sich als lokaler Worker registrieren, solange der Code gültig ist; er wird atomar einmal verbraucht.

# ADR-026: Hardware-Encoding

- Status: umgesetzt; am 2026-12-16 auf ausdrücklichen Wunsch nach `main` zusammengeführt (nicht veröffentlicht, kein Azure-Deployment)
- Datum: 2026-12-15
- Zusammenhang: [Architektur](../../doc/architecture/distributed-transcoder.md), [Worker](../../doc/worker.md), [ADR-019](ADR-019-konvertierung-und-adaptives-streaming.md)

## Ausgangslage

GPU-Encoder sind je Rechner und Treiber verschieden.

## Entscheidung

libx264 ist immer verfügbar. Hardware-Encoder werden nur genutzt, wenn eine echte Test-Kodierung gelingt; bei Fehlern gilt CPU-Fallback (Mehrstufen → sequenziell → CPU). Keine Skalierung über die Quellauflösung. HEVC/AV1 sind nicht Teil der Standardprofile.

## Folgen und Grenzen

Hardware-Encoder wurden nur auf ihr Scheitern im Container geprüft, nicht auf echter Hardware.

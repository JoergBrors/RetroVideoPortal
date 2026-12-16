# ADR-020: Verteilter Transcoder

- Status: umgesetzt; am 2026-12-16 auf ausdrücklichen Wunsch nach `main` zusammengeführt (nicht veröffentlicht, kein Azure-Deployment)
- Datum: 2026-12-15
- Zusammenhang: [Architektur](../../doc/architecture/distributed-transcoder.md), [Worker](../../doc/worker.md), [ADR-019](ADR-019-konvertierung-und-adaptives-streaming.md)

## Ausgangslage

Konvertierung lief in einem Container, der direkt auf Storage und Portal-Daten zugriff. Ein zweiter, stärkerer Rechner ließ sich nicht nutzen.

## Entscheidung

Der Transcoder ist ein eigenständiger Worker mit einheitlichem Auftragsprotokoll (`/api/workers/v1`). Der lokale Docker-Worker und externe Worker sind derselbe Code. Das Portal verwaltet Warteschlange, Zuteilung und Veröffentlichung; der Worker liefert nur Ausgabedateien.

## Folgen und Grenzen

Mehr Bewegliches (Registrierung, Leases, Endpunkte). Rückfall: `docker-compose.legacy-transcoder.yml` behält den alten direkten Konverter.

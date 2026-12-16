# ADR-024: Auftragsgebundene SAS und Übertragungsendpunkt

- Status: umgesetzt; am 2026-12-16 auf ausdrücklichen Wunsch nach `main` zusammengeführt (nicht veröffentlicht, kein Azure-Deployment)
- Datum: 2026-12-15
- Zusammenhang: [Architektur](../../doc/architecture/distributed-transcoder.md), [Worker](../../doc/worker.md), [ADR-019](ADR-019-konvertierung-und-adaptives-streaming.md)

## Ausgangslage

Worker brauchen Lese- und Schreibzugriff, aber nur für ihren Auftrag.

## Entscheidung

Der Worker erhält je Auftrag eine Lese-SAS auf die Quellversion und eine Schreib-SAS auf einen eigenen Ausgabe-Container (je Generation). Für externe Worker auf lokalem Storage wird nur der konfigurierte `Workers:TransferEndpoint` verwendet; `localhost`, einteilige Hostnamen und Docker-interne Namen werden abgelehnt. Keine SAS oder Schlüssel in Logs oder Dateien.

## Folgen und Grenzen

Ausgegebene SAS lassen sich nicht einzeln widerrufen; sie laufen mit dem Auftrag ab.

# ADR-025: Atomare Veröffentlichung

- Status: umgesetzt; am 2026-12-16 auf ausdrücklichen Wunsch nach `main` zusammengeführt (nicht veröffentlicht, kein Azure-Deployment)
- Datum: 2026-12-15
- Zusammenhang: [Architektur](../../doc/architecture/distributed-transcoder.md), [Worker](../../doc/worker.md), [ADR-019](ADR-019-konvertierung-und-adaptives-streaming.md)

## Ausgangslage

Ein halb geschriebenes HLS-Ergebnis darf nie abgespielt werden.

## Entscheidung

Jeder Versuch schreibt in einen eigenen Ausgabe-Container. Das Portal validiert Master, Varianten, Initialisierungsdatei und Segmente und schreibt erst dann den Zeiger (`current.txt`/`playable.txt`) im Basiscontainer; nur das Portal schreibt Zeiger. Abschluss/100 % erst danach (422 bei Validierungsfehler).

## Folgen und Grenzen

Waisen-Container abgebrochener Versuche bleiben bis zum Löschen des Videos; ein Aufräumen nach Alter ist offen.

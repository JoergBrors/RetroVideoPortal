# ADR-028: Dynamische Konfiguration

- Status: umgesetzt; am 2026-12-16 auf ausdrücklichen Wunsch nach `main` zusammengeführt (nicht veröffentlicht, kein Azure-Deployment)
- Datum: 2026-12-15
- Zusammenhang: [Architektur](../../doc/architecture/distributed-transcoder.md), [Worker](../../doc/worker.md), [ADR-019](ADR-019-konvertierung-und-adaptives-streaming.md)

## Ausgangslage

Einstellungen sollen ohne Neustart wirken; `admin-settings.json` löst beim Speichern einen Neustart aus.

## Entscheidung

`transcode-settings.json` wird zur Laufzeit neu gelesen und bei Änderung versioniert. Rangfolge: Deployment-Grenzen vor globaler Einstellung vor Standardwerten; der Auftrag trägt eine Momentaufnahme des Profils. Eine ungültige Datei fällt auf Standardwerte zurück. Laufende Aufträge werden nicht abgebrochen.

## Folgen und Grenzen

Eine worker-spezifische Ebene gibt es nicht. Die Adminseite wurde nur kompiliert und per Handlern getestet, nicht im Browser.

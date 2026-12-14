# Verteilter Transcoder: Baseline und Migrationspfad

Stand: 2026-12-14. Grundlage ist der Entwicklungsauftrag (Pakete P0 bis P8), Referenzcommit `ba4ea8b`.

## Ausgangsstand (bestätigt am Code)

- `RetroVideoPortal.Transcoder` gleicht den finalen Container regelmäßig mit den `hls-*`-Containern ab. Keine Jobs, keine Leases; nur eine Instanz ist vorgesehen.
- Er liest `admin-settings.json`, die Azure-Identität und die Data-Protection-Schlüssel aus dem Portalvolume (nur lesend). Das widerspricht dem Ziel und wird in P2 ersetzt.
- WMV wird zweimal heruntergeladen (schnelle MP4, HLS). HLS-Stufen werden nacheinander kodiert und erst danach einzeln hochgeladen.
- Tests: 72 bestanden vor Beginn von P1.

## Leistungs-Baseline

Kein kontrollierter Benchmark: Docker war beim Start von P0 nicht ansprechbar (Arbeitsspeicher fast voll).
Einzelbeobachtung, nicht reproduzierbar gemessen: ein 594-s-Film in 1080p (H.264, 1,07 GB) brauchte mit vier Stufen 5920 s
bei 4 CPUs einschließlich Upload nach Azurite, während auf demselben Rechner weitere Last lief.

## Zielbild und Reihenfolge

1. P1 (begonnen): Jobmodell, ETag-Übernahme, Leases, Fencing, Maschinenidentität, Worker-API. Standardmäßig aus.
2. P2: Docker-Worker nutzt die API, Bootstrap-Registrierung, eigenes Volume, kein Portalvolume mehr. Portal erzeugt Jobs nach der Finalisierung; der Storage-Abgleich bleibt als Recovery.
3. P6 ist Voraussetzung für die Trennung in P2: ohne jobbezogene SAS hätte der Worker keinen Storage-Zugriff. Die SAS-Ausgabe (`/jobs/{id}/credentials`) wird daher mit P2 umgesetzt.

## Entscheidungen

- Jobs und Worker liegen als JSON-Dokument mit ETag in Azure Table Storage; keine zusätzliche Infrastruktur.
- Ein Job je Quellversion (Speicheridentität, Blob, ETag). Jede Übernahme bekommt einen neuen Fencing Token und eine eigene Ausgabe-Generation.
- Worker-Schlüssel sind zufällige 256-Bit-Werte; gespeichert wird nur der SHA-256-Hash.

## Offen

- `complete` prüft noch keine Ausgabe und veröffentlicht nichts (kommt mit der Generationsumschaltung in P2).
- Verwaltungsoberfläche zum Anlegen und Widerrufen von Workern (P5); bis dahin gibt es keinen Weg, produktiv Codes zu erzeugen.

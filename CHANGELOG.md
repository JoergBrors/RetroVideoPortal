# Changelog

## 0.1.0 — 2026-12-11

- Start der freigegebenen Umsetzung als ASP.NET Core 10 LTS Razor-Anwendung mit Identity, Rollen, SQLite und persistenter Data Protection.
- Landingpage-Anmeldung, Admin-Benutzerpflege, temporäre Kennwörter und erzwungener Passwortwechsel.
- Fortsetzbarer direkter Blockupload in privaten Blob-Storage; serverseitige MP4-Brand-/Größenprüfung, SHA-256 und Versionen.
- Persönliche Videofreigaben mit Mailpit, OTP, Ablauf, Widerruf, optionaler Einmalfreigabe und expliziter Kenntnisnahme.
- Integrierter HTML5-Player und kurzlebige Streaming-URL für externe Player mit Range-Unterstützung und Widerrufsprüfung.
- Docker Compose für Portal, Azurite und Mailpit; persistente Volumes, Healthcheck und interaktives Administrator-Erstsetup.
- Unit-Tests für erlaubte MP4-Brands, MOV/QuickTime-Ablehnung und ISO-BMFF-Boxfehler; Dokumentation aktualisiert.
- Kennwortrichtlinie auf mindestens sechs Zeichen ohne Pflicht-Zeichenklassen gesetzt; Erstadmin-Prompt und erzwungener Kennwortwechsel zeigen dieselbe Regel.

## 0.0.1 — Klickdummy

- Responsive Desktop-/Mobil-Upload-Demo mit Dateiablage, Dateiauswahl, Kamera-/Galerieoptionen und simuliertem Teilen-Menü.
- Fortschritt, Rate, Restzeit, Pause/Fortsetzen/Abbruch und Fehlerzustände als Klicksimulation.
- Proposed ADR-007 bis ADR-010 sowie Mobil-/Uploadkonzept.

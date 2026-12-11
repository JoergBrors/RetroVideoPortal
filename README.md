# retroVideoPortal — v0.0.1

**Entwurfsstand / Klickdummy, nicht produktiv.** Privates Repository. Noch keine Freigabe zur Backend-Implementierung, Veröffentlichung oder Azure-Bereitstellung.

## Im Browser ausprobieren
Repository als ZIP herunterladen (Code → Download ZIP), entpacken und [index.html](index.html) doppelklicken. Alternativ lokal: `python -m http.server 8080` im Repository-Verzeichnis und http://localhost:8080 öffnen. Kein Build, keine externen Abhängigkeiten, kein Netzwerkversand. GitHub zeigt HTML-Dateien im Repository als Quellcode, nicht als Website; GitHub Pages ist bewusst nicht aktiviert.

Der Klickdummy nutzt synthetische Daten und simuliert Rollen, MP4-Upload (nur Metadaten), Mailzustellung, Codeprüfung und Kenntnisnahme. Es werden keine echten Videos hochgeladen, keine Passwörter verarbeitet und keine Mails gesendet. Browserzustand und Klartext-Democodes sind kein Sicherheits- oder Persistenznachweis. Bitte keine echten Empfängeradressen eingeben. Die simulierte Uploader-Ansicht zeigt alle Demo-Daten; echte Besitzerisolation ist erst im Backend vorgesehen.

## Dokumentation
- [Projektanforderungen](doc/anforderungen.md)
- [Architekturentscheidungen (ADR)](doc/adr.md)
- [GUI-Entwurf](doc/gui.md)
- [Umsetzung und Abnahme](doc/abnahme.md)

## Zielstruktur nach Freigabe
`src/Portal/` (ASP.NET Core), `tests/Portal.Tests/`, `tests/Portal.E2E/`, `compose.yaml`, `.env.example`, private persistente SQLite-/Azurite-Volumes. Lizenz und Mailanbieter noch offen. Keine Produktivimplementierung vor ausdrücklicher Freigabe der ADRs und GUI.

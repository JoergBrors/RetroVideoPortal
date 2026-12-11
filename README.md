# retroVideoPortal 0.1.0

Lokales Webportal zum privaten Speichern und Teilen von MP4-Videos. Die App verwendet ASP.NET Core 10 LTS, ASP.NET Core Identity, SQLite, Azure Blob/Table Storage (lokal Azurite) und Mailpit. Die Weboberfläche lehnt sich an den bereitgestellten Retro-Portalentwurf an. Der ursprüngliche HTML-Klickdummy liegt unter [`doc/prototype/legacy-demo.html`](doc/prototype/legacy-demo.html).

## Lokal starten (Docker Desktop)

Voraussetzungen: Docker Desktop mit Compose und eine freigegebene lokale Arbeitskopie.

1. `.env.example` nach `.env` kopieren. Die voreingestellten Ports können dort geändert werden.
2. PowerShell: `./scripts/init-admin.ps1` (oder Bash: `./scripts/init-admin.sh`). Der erste Aufruf baut und startet Portal, Azurite und Mailpit. Danach richtet das Skript interaktiv den ersten Administrator ein. Es existiert kein Standardkennwort.
3. Öffnen: Portal [http://localhost:8080](http://localhost:8080), Mailpit [http://localhost:8025](http://localhost:8025), Healthcheck [http://localhost:8080/health](http://localhost:8080/health). Azurite verwendet lokal die Hostports 11000–11002.
4. Anmelden auf der Portal-Startseite. Als Admin können Sie unter „Benutzer & System“ weitere Uploader/Admins anlegen. Ein temporäres Kennwort wird einmalig angezeigt und muss beim ersten Login geändert werden.

Kennwörter müssen mindestens sechs Zeichen lang sein; Groß-/Kleinbuchstaben, Zahlen und Sonderzeichen sind frei wählbar.

Stoppen: `docker compose down`. Die Daten bleiben in den Docker-Volumes. Vollständiges Zurücksetzen (löscht Benutzer, Videos und lokale Postfächer): `docker compose down -v`.

## Funktionen in 0.1.0

- Anmelde-Landingpage und Benutzer-/Rollenpflege (Admin, Uploader), gesperrte offene Registrierung.
- Direkter, fortsetzbarer Azure-Blockupload mit Status, Rate, Restzeit und Abbruch; private temporäre und endgültige Container.
- Serverprüfung auf MP4-Container, Größenlimit und SHA-256; Videoübersicht und Archivierung.
- Empfängerfreigabe an `.test`-Adressen, Ablauf (bis 30 Tage), Widerruf, optional einmalige Codefreigabe, Mailstatus und optionale Kenntnisnahme.
- Einmalcode ist zehn Minuten gültig, wird nur als HMAC gespeichert und nach höchstens fünf Prüfversuchen gesperrt.
- HTML5-Player mit HTTP-Range; nach Codeprüfung ist zusätzlich ein fünf Minuten gültiger Streaming-Link für externe Player verfügbar. Der Portal-Endpunkt prüft Ablauf und Widerruf bei jedem Abruf.
- Persistente SQLite-/Azurite-/Mailpit-Volumes, `/health`, Bereinigung abgelaufener Uploads und rollenbasierte Seiten.

## Tests und lokale Entwicklung

```powershell
$env:DOTNET_CLI_HOME = Join-Path (Get-Location) '.task-dotnet-home'
dotnet restore RetroVideoPortal.slnx
dotnet build RetroVideoPortal.slnx
dotnet test RetroVideoPortal.slnx
```

Zum Starten ohne Docker müssen Azurite und Mailpit separat lokal laufen. Dann aus `src/RetroVideoPortal.Web` `dotnet run` ausführen und `Storage__ConnectionString`, `Storage__PublicBlobEndpoint`, `Portal__BaseUrl`, `Portal__PublicOrigin` und `Mail__Host` passend setzen. Admin-Einrichtung: `dotnet run -- --init-admin` in einem interaktiven Terminal.

Die MP4-Grenzen, Uploadgröße (Standard 2 GiB), Benutzerquote (10 GiB) und parallelen Blockuploads sind unter `Uploads` konfigurierbar. Storage-Verbindungsdaten werden über Umgebungsvariablen oder lokale Secret-Konfiguration übergeben, nie in Git einchecken.

## Betriebs- und Sicherheitsgrenzen

- Die Compose-Ports sind an `127.0.0.1` gebunden. Compose läuft im Development-Modus für lokale HTTP-Demos; die Datei ist nicht als öffentliche Produktivbereitstellung gedacht.
- SMTP ist auf localhost/Mailpit begrenzt; Mailadressen sind auf synthetische `.test`-Domains beschränkt. Es erfolgt kein externer Mailversand.
- Videos werden nicht öffentlich geschaltet. Upload-SAS ist kurzlebig und gilt nur für den temporären Blob. Der externe Player-Link ist ein kurzlebiges Bearer-Geheimnis; teilen Sie ihn nur mit dem vorgesehenen Empfänger.
- Einmalig bedeutet: Nach erfolgreicher OTP-Prüfung kann der Freigabelink kein zweites Mal eingelöst werden. Die dadurch erteilte Wiedergabesitzung und ihr externer Streaming-Link funktionieren höchstens fünf Minuten und bis Widerruf/Ablauf. Ein externer Player kann die Video-URL samt Ticket kurzzeitig wiederverwenden.
- Zugangsdaten, OTPs, SAS-URLs und Freigabe-Token dürfen nicht protokolliert oder in Screenshots geteilt werden. SQLite, Data-Protection-Schlüssel, HMAC-Key und lokale Medienvolumes sind vertraulich und müssen gemeinsam gesichert werden.
- Vor öffentlichem Betrieb sind HTTPS/Reverse-Proxy, Produktiv-Mail, Azure-Berechtigungen, Backup/Restore, Monitoring, Datenschutzhinweise und unabhängige Sicherheitsprüfung zu konfigurieren.

## Projektunterlagen

- [Anforderungen](doc/anforderungen.md) · [GUI und Screens](doc/gui.md) · [Architekturüberblick](doc/architektur.md) · [Architekturentscheidungen](doc/adr.md)
- [Abnahme-/Umsetzungsübersicht](doc/abnahme.md) · [Upload/Mobil/PWA-Roadmap](doc/upload-mobil-pwa.md) · [Änderungsprotokoll](CHANGELOG.md)
- [Sicherheitsgrenzen](SECURITY.md) · [Mitwirken](CONTRIBUTING.md) · [Roadmap](ROADMAP.md)
- [ADR 007–010](doc/adr/)

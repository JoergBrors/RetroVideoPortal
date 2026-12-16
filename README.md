# retroVideoPortal 0.2.0

Lokales Webportal zum privaten Speichern und Teilen von Videos (MP4 und WMV) mit automatischer Konvertierung in adaptives Streaming. Die App verwendet ASP.NET Core 10 LTS, ASP.NET Core Identity, SQLite, Azure Blob/Table Storage (lokal Azurite) und Mailpit. Die Weboberfläche lehnt sich an den bereitgestellten Retro-Portalentwurf an. Der ursprüngliche HTML-Klickdummy liegt unter [`doc/prototype/legacy-demo.html`](doc/prototype/legacy-demo.html).

**Neu hier? Die [bebilderte Schritt-für-Schritt-Hilfe](doc/hilfe.md)** führt von der Installation über Upload und Freigabe bis zum externen Worker.

![Wiedergabe beim Empfänger](doc/hilfe/bilder/20-empfang-player.png)

## Lokal starten (Docker Desktop)

Voraussetzungen: Docker Desktop mit Compose und eine freigegebene lokale Arbeitskopie.

1. `.env.example` nach `.env` kopieren. Die voreingestellten Ports können dort geändert werden.
2. PowerShell: `./scripts/init-admin.ps1` (oder Bash: `./scripts/init-admin.sh`). Der erste Aufruf baut und startet Portal, Transcoder-Worker, Azurite und Mailpit. Danach richtet das Skript interaktiv den ersten Administrator ein. Es existiert kein Standardkennwort.
3. Öffnen: Portal [http://localhost:8080](http://localhost:8080), Mailpit [http://localhost:8025](http://localhost:8025), Healthcheck [http://localhost:8080/health](http://localhost:8080/health). Azurite verwendet lokal die Hostports 11000–11002.
4. Anmelden auf der Portal-Startseite. Als Admin können Sie unter „Benutzer & System“ weitere Uploader/Admins anlegen. Ein temporäres Kennwort wird einmalig angezeigt und muss beim ersten Login geändert werden.

Kennwörter müssen mindestens sechs Zeichen lang sein; Groß-/Kleinbuchstaben, Zahlen und Sonderzeichen sind frei wählbar.

Stoppen: `docker compose down`. Die Daten bleiben in den Docker-Volumes. Vollständiges Zurücksetzen (löscht Benutzer, Videos und lokale Postfächer): `docker compose down -v`.

## Funktionen

- Anmelde-Landingpage und Benutzer-/Rollenpflege (Admin, Uploader), gesperrte offene Registrierung.
- Direkter, fortsetzbarer Azure-Blockupload mit blobgebundenem Write-SAS, maximaler SAS-Laufzeit, Status, Rate, Restzeit und verzögertem Cleanup; private temporäre und endgültige Container.
- Serverprüfung auf MP4-Container, Größe, Content-Type, Block Blob, ETag und begrenzte Header-Range; serverseitiger Blocktransfer in unveränderliche Versionen. Upload-Sitzungen liegen in Azure Table Storage.
- Empfängerfreigabe an `.test`-Adressen, Ablauf (bis 30 Tage), Widerruf, optional einmalige Codefreigabe, Mailstatus und optionale Kenntnisnahme.
- Einmalcode ist zehn Minuten gültig, wird nur als HMAC gespeichert und nach höchstens fünf Prüfversuchen gesperrt.
- HTML5-Player und direkter Streaming-Link für externe Player mit HTTP Range sowie separatem Read-only-Downloadlink aus privatem Blob Storage. Standard-SAS-Laufzeit 15 Minuten; Heartbeat und Erneuerung prüfen Freigabe/Widerruf. Bereits ausgestellte SAS-Links funktionieren bis zum Ablauf weiter.
- Playback-Sitzungen und zusammengefasste Player-Telemetrie (Standardheartbeat 10 Sekunden) in Azure Table Storage; exakte Streaming-Bytes bleiben unbekannt.
- Automatische Konvertierung in adaptives HLS (WMV zusätzlich in MP4) durch den Docker-Worker.
- Externe Worker (`rvp-worker` 1.1.2) für Windows, Linux und macOS mit Download im Portal, einmaligem Registrierungscode, geführter Einrichtung, Tray und optionaler Hardware-Kodierung.
- Adminseite *Videokonvertierung*: Betriebsart, Profile, Qualitätsstufen, Worker mit Betriebswerten und festen Fernbefehlen, Warteschlange, Speicher, Monitoring, Diagnose.
- Persistente SQLite-/Azurite-/Mailpit-Volumes, `/health`, Bereinigung abgelaufener Uploads und rollenbasierte Seiten.

## KI-Videoanalyse (optional, standardmäßig aus)

Vorschläge für Titel, Beschreibung, Schlagwörter und Szenen aus ausgewählten Einzelbildern über Gemini, OpenAI, Azure AI Foundry oder einen macOS-Agenten. Das Video selbst wird an keinen Anbieter gesendet. Einstieg: [KI-Videoanalyse](doc/AI-VIDEO-ANALYSIS.md) · [Release 0.2.0](doc/RELEASE-0.2.0.md).

## Tests und lokale Entwicklung

```powershell
$env:DOTNET_CLI_HOME = Join-Path (Get-Location) '.task-dotnet-home'
dotnet restore RetroVideoPortal.slnx
dotnet build RetroVideoPortal.slnx
dotnet test RetroVideoPortal.slnx
```

Zum Starten ohne Docker müssen Azurite und Mailpit separat lokal laufen. Dann aus `src/RetroVideoPortal.Web` `dotnet run` ausführen und `Storage__ConnectionString`, `Storage__PublicBlobEndpoint`, `Portal__BaseUrl`, `Portal__PublicOrigin` und `Mail__Host` passend setzen. Admin-Einrichtung: `dotnet run -- --init-admin` in einem interaktiven Terminal.

Die MP4-Grenzen, Benutzerquote (Standard 10 GiB je Benutzer) und parallelen Blockuploads sind unter `Uploads` konfigurierbar. Es gibt keine feste Dateigrößengrenze; eine einzelne Datei kann das noch verfügbare Benutzerkontingent belegen. Zweckgebundene Request-Limits und Uploadstatus-/Retryintervalle stehen unter `RateLimiting` und `Upload`; siehe [Rate-Limit-Diagnose](docs/RATE_LIMITING.md). Storage-Verbindungsdaten werden über Umgebungsvariablen oder lokale Secret-Konfiguration übergeben, nie in Git einchecken.

## Betriebs- und Sicherheitsgrenzen

- Die Compose-Ports sind an `127.0.0.1` gebunden. Compose läuft im Development-Modus für lokale HTTP-Demos; die Datei ist nicht als öffentliche Produktivbereitstellung gedacht.
- SMTP ist auf localhost/Mailpit begrenzt; Mailadressen sind auf synthetische `.test`-Domains beschränkt. Es erfolgt kein externer Mailversand.
- Videos werden nicht öffentlich geschaltet. Upload-SAS ist kurzlebig und gilt nur für den temporären Blob. Der externe Player-Link ist ein kurzlebiges Bearer-Geheimnis; teilen Sie ihn nur mit dem vorgesehenen Empfänger.
- Einmalig bedeutet: Nach erfolgreicher OTP-Prüfung kann der Freigabelink kein zweites Mal eingelöst werden. Die dadurch erteilte Empfängersitzung läuft standardmäßig nach 60 Minuten ab. Streaming-SAS-Links laufen standardmäßig nach 15 Minuten oder mit dem Freigabeablauf ab. Nach Widerruf kann ein bereits ausgestellter Link bis zum SAS-Ablauf weiter funktionieren.
- Die Adminseite speichert bearbeitbare Laufzeitparameter auf dem persistenten Datenvolume in `admin-settings.json`; nach dem Speichern startet der Dienst neu. Zugangsdaten und private Schlüssel sind von diesem Editor ausgeschlossen.
- Azure Storage kann über eine echte System-/User-assigned Managed Identity oder eine Entra-App/einen Service Principal mit Zertifikat angebunden werden. Für den Zertifikatsweg erzeugt der Assistent ein geschütztes PFX und eine öffentliche `.cer`-Datei; der private PFX-Download ist einmalig. Die öffentliche Datei muss in der Entra-App registriert werden.
- Vor der Storage-Auswahl muss die Identität ein Azure-Management-Token erhalten und Storage-Konten der ausgewählten Subscription auflisten können. Benötigt werden mindestens Reader zum Auflisten sowie Storage Blob Data Contributor und Storage Table Data Contributor auf dem Konto. Browser-Uploads erfordern außerdem eine passende CORS-Regel für die Portal-Origin.
- Für Azure werden Blob-SAS als User Delegation SAS ausgestellt. Die Adminfunktion kann User Delegation Keys widerrufen und beide Account Keys rotieren, um Delegation-, Service- und Account-SAS zu invalidieren. Dafür braucht die Identität `Microsoft.Storage/storageAccounts/revokeUserDelegationKeys/action` und `Microsoft.Storage/storageAccounts/regeneratekey/action`; externe Anwendungen mit Account Keys müssen nach der Rotation aktualisiert werden. Azure kann eine kurze Verzögerung beim Widerruf haben.
- Lokales Compose nutzt weiterhin Azurite und den lokalen Storage-Connection-String. Zu den editierbaren Laufzeitparametern gehören Storage-Container, Endpunkte und SAS-Laufzeiten, Upload-/Wiedergabe-/Aufbewahrungswerte, Rate Limits, Portal- und Mailparameter sowie Logging.
- Zugangsdaten, OTPs, SAS-URLs und Freigabe-Token dürfen nicht protokolliert oder in Screenshots geteilt werden. SQLite, Data-Protection-Schlüssel, HMAC-Key und lokale Medienvolumes sind vertraulich und müssen gemeinsam gesichert werden.
- Vor öffentlichem Betrieb sind HTTPS/Reverse-Proxy, Produktiv-Mail, Azure-Berechtigungen, Backup/Restore, Monitoring, Datenschutzhinweise und unabhängige Sicherheitsprüfung zu konfigurieren.

## Projektunterlagen

- Anleitungen: [Hilfe mit Bildschirmfotos](doc/hilfe.md) · [Worker-Anleitung](doc/worker.md)
- [Anforderungen](doc/anforderungen.md) · [GUI und Screens](doc/gui.md) · [Architekturüberblick](doc/architektur.md) · [Architekturentscheidungen](doc/adr.md)
- [Abnahme-/Umsetzungsübersicht](doc/abnahme.md) · [Upload/Mobil/PWA-Roadmap](doc/upload-mobil-pwa.md) · [Änderungsprotokoll](CHANGELOG.md)
- [Sicherheitsgrenzen](SECURITY.md) · [Mitwirken](CONTRIBUTING.md) · [Roadmap](ROADMAP.md)
- [ADR 007–011 und KI-ADRs](doc/adr/)
- KI-Analyse: [Überblick](doc/AI-VIDEO-ANALYSIS.md) · [Architektur](doc/AI-ARCHITECTURE.md) · [Anbieter](doc/AI-PROVIDERS.md) · [Bildextraktion](doc/AI-FRAME-EXTRACTION.md) · [Bündelung](doc/AI-BATCH-PROCESSING.md) · [Kosten](doc/AI-COST-MANAGEMENT.md) · [Datenschutz](doc/AI-PRIVACY.md) · [Sicherheit](doc/AI-SECURITY.md) · [Messwerte](doc/AI-BENCHMARKS.md) · [Fehlersuche](doc/AI-TROUBLESHOOTING.md)
- Transcoder: [Architektur](doc/architecture/distributed-transcoder.md) · [ADR-020 bis ADR-028](docs/ADR/README.md)

## Netzwerk- und Performanceanalyse

Der lokale Netzwerkmetadaten-Analyzer liegt unter [PcapToLLM](PcapToLLM/README.md). Neue Ausgaben priorisieren HTTP-Status, TCP-Fenster und Durchsatzaggregate und kürzen Einzelereignisse adaptiv. Profile sind unter `PcapToLLM/config/profiles` dokumentiert.

- [Performancebericht](docs/PERFORMANCE.md) · [Netzwerkanalyse](docs/NETWORK_ANALYSIS.md) · [Uploadarchitektur](docs/UPLOAD_ARCHITECTURE.md)
- [Rate Limits, 429-Wiederholung und Uploadstatus](docs/RATE_LIMITING.md) · [Architekturergänzung](docs/ARCHITECTURE.md) · [Betriebsanforderungen](docs/REQUIREMENTS.md)
- [Streamingarchitektur](docs/STREAMING_ARCHITECTURE.md) · [Telemetrie](docs/TELEMETRY.md) · [SAS-Sicherheit](docs/SAS_SECURITY.md)
- [Storagearchitektur](docs/STORAGE_ARCHITECTURE.md) · [Datenmodell](docs/DATA_MODEL.md) · [Versionierung](docs/VIDEO_VERSIONING.md) · [Migration](docs/MIGRATION.md)
- [SAS-Umsetzungsbericht](docs/SAS_SECURITY_IMPLEMENTATION_REPORT.md) · [Finalisierungstestbericht](docs/STORAGE_FINALIZATION_TEST_REPORT.md)
- [Benchmarkwerkzeuge](tools/benchmarks/README.md) · [Troubleshooting](docs/TROUBLESHOOTING.md) · [ADRs](docs/ADR/README.md)
- [Drei Abnahmeszenarien](docs/ACCEPTANCE_SCENARIOS.md)
- [Implementierungsbericht](IMPLEMENTATION_REPORT.md) · [Performancebericht](PERFORMANCE_REPORT.md) · [Testbericht](TEST_REPORT.md)
- [HTTP-429-Optimierungsbericht](docs/HTTP_429_OPTIMIZATION_REPORT.md)

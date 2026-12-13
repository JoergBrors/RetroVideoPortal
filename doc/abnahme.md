# Implementierungs- und Abnahmestand 0.1.0

## Implementiert

- Razor-Webapp mit Landingpage-Anmeldung, Identity/Rollen, Einmal-Kennwortwechsel und Admin-Benutzerpflege.
- Private Videoablage, direkter Blockupload mit blobgebundenem kurzlebigem SAS, MP4-Brand-, ETag-, Größen- und Content-Type-Prüfung sowie storage-interner Kopie in anwendungsseitig unveränderliche finale Versionen; verzögerter Cleanup.
- Link-/Codefreigabe, Ablauf/Widerruf, einmalige Einlösung, Mailpit, Kenntnisnahme und getrennte Statusanzeige.
- Browserplayer und externer Streaming-Link mit direkten Blob-Range-Anfragen, separatem Read-only-Download-SAS und Playback-Telemetrie; exakte übertragene Bytes bleiben unbekannt.
- Compose-Stack mit Portal, Azurite, Mailpit und persistenten Volumes; Healthcheck und Admin-Erstsetup.

## Automatisierte Tests

`dotnet test tests/RetroVideoPortal.Tests/RetroVideoPortal.Tests.csproj --no-restore`: 25 Unit-Tests bestanden. Neue Tests prüfen SAS-Ressource, Berechtigungen, HTTPS, Laufzeitgrenze, Download-Disposition und das Sperren von Freigaben vor COMPLETED. `PcapToLLM`: 15 synthetische/Unit-Tests aus dem früheren Lauf, einschließlich TCP-Fenster, Serviceklassifizierung, Secret-Redaktion und Vergleich. Dies ersetzt keine vollständige Browser-/Sicherheitsprüfung.

## Vor Nutzung prüfen

1. Mit Docker Desktop `./scripts/init-admin.ps1` ausführen; Portal, `/health` und Mailpit öffnen.
2. Admin anlegen, Uploader anlegen, Kennwortwechsel durchspielen und Benutzer deaktivieren/aktivieren.
3. Echte Test-MP4 blockweise hochladen, Browser-Range-Wiedergabe testen, Sitzung pausieren/fortsetzen und Uploadgrenze prüfen.
4. An `.test`-Adresse teilen; Link im Mailpit öffnen, falschen und gültigen Code prüfen, Player in Browser und externem Player starten.
5. Einmalige Freigabe nach erfolgreicher Codeprüfung erneut öffnen; Streaming-Link nach Ablauf und nach Widerruf testen. Bereits ausgestellte SAS bleibt bis zu 15 Minuten gültig.
6. Kenntnisnahme-Modus bestätigen; Mailstatus und Bestätigung unabhängig prüfen.
7. Portal/Azurite/Mailpit neu starten und Persistenz prüfen. Volumes nur gezielt löschen.

## Noch offene Verifikation

- Der .NET-Build und die Unit-Tests wurden ausgeführt. Ein echter Azurite-Upload mit großen Dateien, Browser-E2E und Mobilgeräteprüfung stehen noch aus.
- Docker Engine war während der Netzwerk-/Performanceoptimierung nicht erreichbar; keine neuen Docker- oder Azurite-Benchmarks und keine der drei Netzwerkaufnahmen wurden durchgeführt.
- Interoperabilität mit Azure Cloud Storage, externe Mailzustellung, Reverse-Proxy/HTTPS, Backups/Wiederherstellung, Codec-Kompatibilität und unabhängige Sicherheitsprüfung sind nicht abgenommen.
- Azure Managed Identity/User Delegation SAS bleibt offen; die aktuelle SAS-Erstellung benötigt Storage-Key-Zugriff. Blob-SDK-Logging, Inhalt-Logging und Distributed Tracing sind für den Blobclient deaktiviert.
- SAS-/Finalisierungsdetails und die nicht ausgeführten Race-/Azurite-/Performance-Abnahmen stehen in [SAS-Umsetzungsbericht](../docs/SAS_SECURITY_IMPLEMENTATION_REPORT.md) und [Finalisierungstestbericht](../docs/STORAGE_FINALIZATION_TEST_REPORT.md).
- Keine Veröffentlichung, kein Push und kein Azure-Deployment.

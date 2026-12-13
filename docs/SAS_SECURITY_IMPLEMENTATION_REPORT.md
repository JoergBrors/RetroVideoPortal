# SAS-Implementierungsbericht

Stand: 2026-12-13. Dieses Dokument trennt Quellcodebefunde, synthetische Tests und nicht ausgeführte Integrationsmessungen.

## Vorheriger Istzustand

- Upload-SAS: einzelner Blob, Resource=b, Create|Write, 60 Minuten über Uploads:SasMinutes.
- Container: private video-temp für temporäre Daten und private videos-private für finale Versionen.
- Pfad: serverseitig aus Eigentümer-ID plus GUID gebildet; Benutzer kontrollierte keinen Storage-Pfad.
- Finalisierung: bis 512 MiB StartCopyFromUriAsync mit Source IfMatch und Destination IfNoneMatch; darüber StageBlockFromUriAsync je Bereich mit Source IfMatch und CommitBlockList IfNoneMatch.
- Wiedergabe: einzelner finaler Blob, Read-only-SAS, maximal 15 Minuten und begrenzt durch Freigabe.
- Bereits ausgestellter Upload-SAS konnte nach COMPLETED bis zum Ablauf den temporären Blob verändern. Da die finale Version in einem anderen Container lag, erhielt der Token keine direkte Berechtigung auf diese Version. Der sofort gelöschte temporäre Blob konnte mit dem alten SAS erneut erstellt werden; wiederkehrende Cleanup-Prüfung fehlte.
- Kein Container-SAS, Account-SAS oder Storage-Key wurde an den Browser übergeben. Im Anwendungscode wurden keine SAS-URLs oder Signaturen protokolliert.

## Änderungen

- Blobpfad jetzt {upload-id}/source.mp4; Upload-ID ist serverseitig eine zufällige GUID.
- Standard Upload-SAS 30 Minuten, maximale Ausgabezeit 120 Minuten ab Sitzungsstart. Ausstellen/Erneuern ist Eigentümer- und Statusgebunden. Alte ausgegebene SAS bleiben bis zum Ablauf gültig.
- Upload-SAS bleibt Blob-Ressource b und Create|Write. Playback- und Download-SAS bleiben getrennte Blob-Ressourcen mit Read; Download setzt Content-Disposition attachment. Produktiv-SAS verlangen HTTPS.
- Konfigurationsbereiche Storage:Containers, Storage:Sas, Storage:Cleanup sowie Uploads:MaxActiveSessionsPerUser sind ergänzt. Compose nutzt für bestehende Persistenz weiterhin alte Containernamen und HTTP für lokales Azurite. Änderungen an Containernamen werden nicht automatisch migriert.
- Session speichert SAS-Ablauf, Transferabschluss, Verifizierungszeiten, Source-/Finalized-ETag, tatsächliche Größe, VideoVersionId, kontrollierten Fehlercode, CopyOperationId und finalen Pfad.
- Status FINALIZING wird vor der Storagekopie persistent. Ziel wird nach Größen-, Blobtyp-, Content-Type-, ETag- und MP4-Headerprüfung registriert. Ziel wird mit IfNoneMatch vor Überschreiben geschützt.
- Staging-Blob wird nach Abschluss nicht sofort gelöscht. Periodischer Cleanup wartet auf Sessionablauf und letzte SAS-Ablaufzeit plus 24 Stunden Retention und wiederholt danach die Löschung. Er verändert keine finalen Videos.
- Azure Blob SDK Logging, Inhaltslogging und Distributed Tracing sind für den Blobclient deaktiviert. Anwendungen protokollieren nur Upload-ID, Status und sachliche Messwerte, nicht SAS-URLs.

## Storage-Operationen und Race-Schutz

Verwendete SDK-Version: Azure.Storage.Blobs 12.27.0, Blob service version 2025-11-05 (entspricht dem im Projekt registrierten BlobClientOptions-ServiceVersion).

- Bis 512 MiB: StartCopyFromUriAsync, Quell-IfMatch, Ziel-IfNoneMatch, WaitForCompletionAsync.
- Über 512 MiB: StageBlockFromUriAsync mit Quell-IfMatch pro Range; CommitBlockListAsync mit Ziel-IfNoneMatch.
- Nach Kopie: Zielproperties und MP4-Header werden geprüft; die Quell-ETag wird erneut gelesen. Wenn die Quelle wechselte, wird die Zielkopie verworfen.
- Interner Kopier-SAS ist blobgebunden, Read-only und nur im Storage-Steuerpfad verwendet. Er gelangt nicht in Browserantworten oder Anwendungscode-Logs.

Die Bedingungen machen einen TOCTOU-Wechsel kontrolliert erkennbar. Sie ersetzen keinen Kryptohash und keine WORM-Sperre. Für die mehrteilige Kopie liefert die SDK-Aufrufserie keine einzelne CopyOperationId; diese bleibt dort leer. Azurite- und Azure-Verhalten sind noch nicht lokal mit Integrationstests geprüft.

## Tests und Messungen

- Build: erfolgreich, 0 Fehler.
- Automatisierte Tests: 25 bestanden; drei SAS-Unit-Tests prüfen sr, sp, spr, Ablaufgrenzen und Download-Disposition. Ein weiterer Test verhindert Freigaben vor COMPLETED; der Entity-Roundtrip prüft neue Sessionfelder.
- JavaScript-Syntax: node --check für upload.js bestanden.
- Azurite Security-/Race-Tests, Portalneustart, 429-End-to-End und Storage-Kopie: nicht ausgeführt, weil Docker Engine in dieser Umgebung nicht erreichbar war.
- 1-GiB-Test, Dauer, Durchsatz, Speicherverbrauch, Netzwerk-Capture, temporärer/finaler Verbrauch und 429-Zähler: nicht gemessen. Keine Messwerte werden geschätzt oder erfunden.

Vollständige Prüfliste: [Storage-Finalisierungstestbericht](STORAGE_FINALIZATION_TEST_REPORT.md).

## Bestehende Daten und Einschränkungen

Keine Volumes, Datenbankdateien oder Videos wurden migriert oder gelöscht. Die Compose-Defaultnamen bleiben für Kompatibilität video-temp und videos-private, obwohl video-uploads/video-finalized als mögliche konfigurierbare Namen dokumentiert sind. Ein Wechsel benötigt Dry Run und separate Migration; siehe [MIGRATION.md](MIGRATION.md).

Die SAS-Laufzeit begrenzt ein bestehendes Token, widerruft es aber nicht. Ein Benutzer kann bis zu diesem Ablauf temporäre Daten neu erstellen; Cleanup fängt dies erst nach Ende der Berechtigung plus Retention ab. Storage-Administratoren können finale Blobs weiterhin ändern. Es gibt keine Storage-seitige Immutability Policy.

## Empfehlung für Azure-Betrieb

HTTPS erzwingen; private Container verwenden; SAS-Laufzeiten anhand echter langsamer Uploads kalibrieren; Upload-Maximum und Retention überwachen; eine Identity-/User-Delegation-SAS-Architektur separat prüfen, bevor Account-Key-Signierung im Portal eingesetzt wird. Vor Produktivfreigabe die vollständigen Azurite/Azure Race-, 1-GiB-, 429-, Neustart- und Range-Tests ausführen.

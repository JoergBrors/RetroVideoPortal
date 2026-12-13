# ADR-018: Blob-SAS, getrennte Uploadbereiche und unveränderliche Videoversionen

- Status: Umgesetzt; lokale Storage-Integration nicht abgenommen
- Datum: 2026-12-13

## Ausgangslage und Risiko

Der bestehende direkte Upload verwendete schon blobgebundene Create/Write-SAS in einem privaten temporären Container und einen getrennten privaten Zielcontainer. Die SAS-Laufzeit betrug 60 Minuten. Finalisierung nutzte Quell-ETag- und Ziel-IfNoneMatch-Bedingungen. Ein ausgestellter SAS ließ sich nicht einzeln widerrufen und konnte den temporären Blob bis Ablauf erneut verändern. Sofortige Staging-Löschung war daher nicht dauerhaft.

## Entscheidung

Uploads bleiben direkt vom Browser zum privaten Staging-Blob. Der Server erzeugt zufällige Upload-IDs und den Pfad {upload-id}/source.mp4. Upload-SAS ist genau ein Blob mit Create|Write, standardmäßig 30 Minuten, und darf bis höchstens 120 Minuten nach Sitzungsstart erneuert werden. Für Produktion ist HTTPS verpflichtend. Keine Container- oder Account-SAS werden an Browser ausgegeben.

Finale Versionen verbleiben in separatem privatem Container. Storage-interne Übernahme ist an Quell-ETag und Ziel-IfNoneMatch gebunden. Große Dateien werden über bedingte serverseitige Range-Kopien verarbeitet. FINALIZING und Copy-Operation-ID (soweit vorhanden) werden gespeichert. Abgeschlossene finale Namen werden nicht überschrieben. Read-SAS für Streaming und Download sind getrennte blobgebundene Berechtigungen.

Temporäre Daten werden nach Session-/SAS-Ablauf plus Retention wiederkehrend bereinigt. Bestehende Containerdefaults bleiben erhalten, um bestehende Daten nicht ohne Migration zu verbergen. Administrative WORM-Richtlinien werden nicht eingeschaltet.

## Erwogene Alternativen

- Container-SAS oder Account-SAS im Browser: verworfen, da mehr Blobs/Rechte erreichbar wären.
- Upload durch Portal-Proxy: verworfen, weil Videodaten vollständig durch den Portalserver flössen.
- Quell-Löschung sofort bei COMPLETED: verworfen, da gültige SAS die Quelle wiederherstellen kann.
- Azure WORM/Immutability Policy: nicht aktiviert; Kosten, administrative Folgen und Azurite-Unterstützung erfordern eigene Entscheidung.
- Neue Containerdefaults erzwingen: nicht automatisch, da bestehende Datensätze den Containernamen nicht mitführen und bei Konfigurationswechsel nicht mehr lesbar wären.

## Konsequenzen

Ein bereits ausgegebener Upload-SAS kann bis zur Ablauffrist weiter auf den temporären Blob schreiben. Das kann vorübergehend zusätzlichen Storage belegen. Die finale Videoversion ist davon getrennt und nicht über Upload-SAS beschreibbar. Nach erfolgter Finalisierung bleiben Shares und Kenntnisnahmen an die ursprüngliche VideoVersionId gebunden.

ETags binden Storageoperationen an eine Blobversion, sind aber keine kryptografischen Datei-Hashes. Anwendungsseitige Unveränderlichkeit schützt nicht gegen privilegierte Storage-Administratoren. Der Downloadpfad prüft Empfängerticket und Freigabe und stellt danach nur Read-SAS mit Attachment-Disposition aus.

## Kompatibilität und Tests

SDK-Operationen: StartCopyFromUriAsync für bis 512 MiB sowie StageBlockFromUriAsync und CommitBlockListAsync darüber. Die lokale SAS-Unit-Test-Suite prüft sr, sp, spr, Ablauf und Download-Disposition. Build und synthetische Unit-Tests ersetzen keine Azurite-/Azure-Integration. Azurite-Unterstützung von bedingten Kopien und 1-GiB-Verhalten ist in der aktuellen Umgebung offen; es gibt keinen ungeschützten Copy-Fallback.

Details und Restprüfungen: [SAS-Sicherheit](../SAS_SECURITY.md), [Storage-Architektur](../STORAGE_ARCHITECTURE.md), [Finalisierungstestbericht](../STORAGE_FINALIZATION_TEST_REPORT.md), [Umsetzungsbericht](../SAS_SECURITY_IMPLEMENTATION_REPORT.md).

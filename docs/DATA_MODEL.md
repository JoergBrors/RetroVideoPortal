# Upload-Datenmodell

Upload-Sessions liegen in Azure Table Storage unter PartitionKey=OwnerId und RowKey=UploadId. Bestehende Felder für Eigentümer, Originaldateiname, Titel, Beschreibung, erwartete Größe, Staging-Blobpfad, Sitzungsablauf, Status und ETag bleiben erhalten.

Ergänzt wurden SAS-Ablauf, Transferabschluss, Prüfstart/-ende, Quell- und Ziel-ETag, tatsächliche Größe, VideoVersions-ID, kontrollierter FailureReasonCode, CopyOperationId und finaler Blobpfad. Neue Entitätsfelder sind beim Lesen älterer Tabellenzeilen nullable oder mit leerem Standardwert versehen. Keine SAS-URL und keine Signatur werden persistiert.

Der finale Videodatensatz wird unter dem Eigentümer und der Upload-ID angelegt. Freigaben referenzieren weiterhin die ausgewählte VideoVersionId; neue Uploadversionen ändern ältere Freigaben und Kenntnisnahmen nicht.

Die aktuelle Speicherung nutzt Azure Table Storage sowie die bestehende SQLite-Installation für Identity. Es wurde kein paralleles Upload-Datenmodell oder automatisches Datenbank-Migrationsskript ergänzt. Feldumstellung erfolgt additiv und rückwärtslesbar.

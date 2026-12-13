# Architekturergänzung: Upload-SAS und Videofinalisierung

Der Browser bleibt direkter Client zum privaten Staging-Blob und zum finalen Playback-Blob. Portal verarbeitet Authentifizierung, Status, Metadaten und begrenzte Headerprüfung; es proxyt keine Videodaten.

Uploads verwenden serverseitige zufällige IDs und Blob-spezifische Create/Write-SAS mit konfigurierter Maximaldauer. Finalisierung prüft die Quelle, verwendet ETag-Conditions beim storage-internen Kopieren und setzt FINALIZING/COMPLETED persistent. Separate Read-SAS werden erst nach Prüfung des Empfängertickets und der Freigabe erstellt.

Der Cleanup wartet auf SAS-Ablauf plus Retention und berührt keine finalen Versionen. Containerdefaults bleiben mit vorhandenen Compose-Volumes kompatibel; ein Containerwechsel bedarf Dry Run und Datenmigration.

Details: [SAS-Sicherheit](SAS_SECURITY.md), [Storage-Architektur](STORAGE_ARCHITECTURE.md), [Uploadarchitektur](UPLOAD_ARCHITECTURE.md), [Datenmodell](DATA_MODEL.md), [Videoversionierung](VIDEO_VERSIONING.md), [Migration](MIGRATION.md), [ADR-018](ADR/ADR-018-sas-und-immutable-video-versions.md).

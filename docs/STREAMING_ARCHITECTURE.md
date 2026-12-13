# Streaming- und Download-Architektur

Nach Empfängerticket-Prüfung, gültiger Freigabe und eindeutiger VideoVersionId kann der Empfänger eine blobgebundene Read-only-SAS für eine finale Version erhalten. Der HTML5-Player lädt direkt von Blob Storage und kann HTTP Range/Seek verwenden; der Portalserver transportiert keine Videodaten.

Der externe Streaminglink ist ein kurzlebiges Bearer-Geheimnis. Ein eigener Download-Endpunkt prüft dasselbe Empfängerticket, Freigabe und Version und erzeugt eine getrennte Read-only-SAS mit Content-Disposition attachment. Upload-SAS ist auf den temporären Container beschränkt und kann keine finale Videoversion lesen oder schreiben.

Playback-SAS und Download-SAS laufen standardmäßig nach 15 Minuten oder mit der Freigabe ab. Widerruf stoppt neue Ausgaben und Portalautorisierung; bereits ausgestellte SAS können bis zu ihrem Ablauf verwendbar bleiben. Produktiv-SAS verlangen HTTPS. Direkte Range-Requests und tatsächliche Bytes sind nicht vollständig durch Portaltelemetrie belegbar.

Siehe [SAS-Sicherheit](SAS_SECURITY.md), [ADR-018](ADR/ADR-018-sas-und-immutable-video-versions.md) und [Uploadarchitektur](UPLOAD_ARCHITECTURE.md).

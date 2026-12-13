# ADR-013: Direkter Blobstream und SAS-Widerruf

- Status: angenommen.
- Ausgangslage: Portal soll große Videobytes nicht proxen.
- Entscheidung: Browser nutzt blobgebundene Read-SAS und HTML5 Range Requests; Portal speichert Autorisierung und Playback-Telemetrie. Upload- und Read-SAS bleiben getrennt.
- Alternativen: Portalstream-Proxy; dauerhafte öffentliche URL; Container öffentlich machen.
- Begründung: Bandbreite und Speicherzugriff bleiben direkt und private Container bleiben privat.
- Konsequenzen: Aktive SAS kann bis zum Ablauf weiter gültig sein. Portalwiderruf stoppt neue Portalautorisierung, nicht garantiert aktive URL.
- Einschränkungen: HTML5-Playback zeigt keine vollständigen empfangenen Bytes. Lokales HTTP gilt nur der Loopback-Entwicklung; Produktion benötigt HTTPS.
- Test: Browser-Netzwerkprotokoll mit Range/Seek und widerrufener Freigabe; keine Netzwerkaufzeichnung im aktuellen Lauf.

Für sichere getrennte Upload-/Finalbereiche, 30-Minuten-Upload-SAS, 120-Minuten-Gesamtmaximum, Write-/Read-Scopes, Cleanup und ETag-gebundene Finalisierung siehe die spätere Entscheidung [ADR-018](ADR-018-sas-und-immutable-video-versions.md). Download erhält eine eigene Read-only-SAS mit Attachment-Disposition. SAS-Widerruf bleibt bis zum Ablauf begrenzt.

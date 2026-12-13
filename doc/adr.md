# Architecture Decision Records — 0.1.0
Die grundlegende Umsetzung wurde zur lokalen Implementierung freigegeben. Der Betrieb bleibt eine lokale Entwicklungs-/Demoumgebung; Veröffentlichung und Cloudbereitstellung sind nicht freigegeben.

## ADR-001 — Modularer Monolith und UI
Kontext: selbst hostbares Portal ohne unnötige Dienste. Entscheidung: ASP.NET Core mit Razor Pages, Identity, serverseitiger Autorisierung und Adaptern für Storage und Mail. Statischer HTML/CSS/JS-Klickdummy ohne Framework als Designvorlage. Alternative SPA/API erhöht Aufwand. Konsequenz: einfache Bereitstellung, Backend erst nach Freigabe.
## ADR-002 — Persistenz und Modell
SQLite ausschließlich für Identity und Portaleinstellungen; persistent, geschützt. Private Blob-Container für MP4. Table-Entitäten:
- VideoVersion: PartitionKey=OwnerId, RowKey=VersionId; VideoId, Titel, BlobKey, SHA256, CreatedUtc, SizeBytes. Keine Überschreibung.
- Share: PartitionKey=ShareId, RowKey=share; OwnerId, VersionId, RecipientEmail, Mode, ExpiresUtc, RevokedUtc, MailStatus, ProviderMessageId, AccessTokenDigest.
- Challenge: gleiche Partition, RowKey=challenge; CodeHmac, ExpiresUtc, Attempts, ConsumedUtc.
- Acknowledgment: gleiche Partition, RowKey=ack; RecipientEmail, ShareId, VersionId, AcknowledgedUtc. Nur einmal per bedingtem Insert/Transaktion.
- MailEvent: gleiche Partition, RowKey=event:<provider-event-id>; EventType, EventUtc.
- UploadSession: PartitionKey=OwnerId, RowKey=UploadId; temporärer Blob-Key, Metadaten, erwartete Größe, Status, Erstell-/Ablaufzeit; ETag-Updates.
- PlaybackSession: PartitionKey=ShareId, RowKey=PlaybackSessionId; VideoVersionId, Player-/Transferstatus, Played-/Buffered-Ranges (je maximal 100), Position, Dauer, Sequenz und Messquelle.
Vorschlag: Owner-/Provider-Lookup-Indizes als separate Table-Entitäten, konsistent reparierbar. ETags und atomare Transaktionen je Freigabepartition; keine Cross-Partition-Atomarität versprechen. Blob-Upload-Fehler und verwaiste Blobs bereinigen. Alternative SQL für alles widerspricht vereinbarter Storage-Aufteilung.
## ADR-003 — Zugriff und Widerruf
Zufälliger hochentropischer Linktoken (nur Digest speichern), separater Einmalcode per Mail, HMAC mit serverseitigem Secret, 10 Minuten Codegültigkeit, 5 Fehlversuche, atomarer Verbrauch, Rate-Limits, kein Code in Logs. Nach Prüfung eingeschränkte Empfängersitzung und auf eine finale Videoversion beschränktes Read-SAS (Standard 15 Minuten, maximal bis zum Share-Ablauf). Der Browser streamt direkt aus Blob Storage; Heartbeat und SAS-Erneuerung prüfen Sitzung, Share, Version und Widerruf. Bereits ausgestellte SAS-Links funktionieren bis Ablauf weiter; bereits empfangene Bytes sind nicht rückholbar. HTTPS, CSRF, Cookie-Schutz, keine Secrets in Git.
## ADR-004 — Zwei unabhängige Statusachsen
Mailadapter: zunächst ausstehend, danach Versendet nur bei Providerannahme, Zugestellt nur bei verifiziertem Zustellereignis, Fehler separat. Webhook authentifizieren, deduplizieren, Reihenfolge robust behandeln. Kenntnisnahme: Nicht erforderlich / Offen / Bestätigt; unveränderlicher expliziter UTC-Beleg. Kein Status aus Playback abgeleitet. Lokaler Testadapter mit simulierten Zustellereignissen; Anbieter offen.
## ADR-005 — Betrieb
Docker Compose Portal + Azurite, SQLite/Azurite-Volumes; Konfiguration per Umgebung, Beispiel ohne Secrets. Azure F1 nur nach Schreib-/Neustarttest SQLite; echte Blobs/Tables, begrenzte Tester, Kosten separat. Keine Veröffentlichung oder Bereitstellung jetzt. Datenaufbewahrung, Backup/Restore, Lizenz, Mailanbieter, konkrete Laufzeitversion und Aufbewahrungsfristen vor Pilot klären.
## ADR-006 — Retro-GUI
1990er Desktop-/Webstil: graue 3D-Rahmen, Navy-Titelleisten, Systemschrift, Tabellen, klare Statuswörter. Responsiv, Tastaturbedienung und sichtbarer Fokus; keine blinkenden Elemente. Rollenwechsel im Dummy ist ausdrücklich simuliert. Alternative moderne Kartenoberfläche zurückgestellt. Freigabe durch Nutzer vor Umsetzung.

## Neue Entscheidungsvorschläge
Die folgenden Zusatzentscheidungen wurden lokal umgesetzt bzw. bleiben als Roadmap gekennzeichnet. Die Implementierung ist keine öffentliche Produktivbereitstellung:
- [ADR-007 — Direkter blockweiser Blob-Upload via SAS](adr/adr-007-direkter-blob-upload.md)
- [ADR-008 — PWA und mobile Unterstützung](adr/adr-008-pwa-mobile.md) (Roadmap)
- [ADR-009 — Smartphone-Teilen-Menü](adr/adr-009-share-target.md) (Roadmap)
- [ADR-010 — Videoformate und Codecs](adr/adr-010-videoformate.md)
- [ADR-011 — Direkte Videowiedergabe und Telemetrie](adr/adr-011-direktstreaming-telemetrie.md)
- [ADR-012 — Upload-Verifikation und idempotente Finalisierung](../docs/ADR/ADR-012-upload-verifikation.md)
- [ADR-013 — Streaming, Telemetrie und SAS-Ablauf](../docs/ADR/ADR-013-streaming-und-sas.md)
- [ADR-014 — Uploadparameter und lokale Benchmarkmethodik](../docs/ADR/ADR-014-upload-tuning.md)
- [ADR-015 — PcapToLLM Exportpriorität und TCP-Fenster](../docs/ADR/ADR-015-pcap-analyse.md)
- [ADR-016 — Datensparsame Statusmessung](../docs/ADR/ADR-016-telemetrie-datenschutz.md)
- [ADR-018 — Blob-SAS, getrennte Uploadbereiche und unveränderliche Videoversionen](../docs/ADR/ADR-018-sas-und-immutable-video-versions.md)

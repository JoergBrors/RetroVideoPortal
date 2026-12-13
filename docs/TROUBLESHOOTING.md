# Netzwerk- und Uploaddiagnose

- `APINotImplemented` beim Kopieren: Azurite-API-Implementierung für Storage-seitige Kopie prüfen oder aktuellen kompatiblen Azurite-Stand verwenden. Portal proxyt keine Videodaten.
- HTTP 429: `X-RateLimit-Policy` bezeichnet eine ASP.NET-Portalpolicy; `X-RateLimit-Component: AzureBlobStorage` kennzeichnet eine serverseitige Storage-Ablehnung. Bei direkten `PUT`-Blockantworten stammt die Antwort vom Blob-Endpunkt. `Retry-After` wird ausgewertet. Für PCAP-Diagnose Domain/Route und unkritische Antwortheader prüfen; SAS-Query, Cookies und vollständige URLs niemals exportieren. Siehe [Rate Limits](RATE_LIMITING.md).
- Portal-429 nach Blob-Commit: im Uploadstatus „Fortsetzen“ wählen. Es wird nur die idempotente Finalisierung wiederholt; der Browser startet nicht erneut mit der Dateiübertragung.
- Azure-Blob 403 mitten im Upload: dieselbe Sitzung fordert eine neue SAS an. Maximal bis zur konfigurierten Upload-Gesamtdauer (Standard 120 Minuten ab Start) wird erneuert; danach ist eine neue Uploadsitzung nötig. Bereits committete Blocks derselben Datei bleiben für Fortsetzen erkennbar.
- Finalisierung hängt bei FINALIZING: Portalstatus lesen; ein laufender Azure Copy wird nicht parallel neu gestartet. Abgebrochene/fehlgeschlagene Copy-Ziele werden nur mit passender Ziel-ETag entfernt und danach neu geprüft. Nicht mit Container-SAS oder unbedingtem Kopieren umgehen.
- Temporäre Daten nach COMPLETED: ein alter Upload-SAS ist bis Ablauf weiterhin gültig. Der Cleanup wartet bis SAS-Ablauf plus Retention und wiederholt die Löschung. Finalisierte Container nicht manuell umbenennen oder aus Compose-Volumes löschen.
- Upload bleibt bei `VERIFYING`: Status-GETs lesen den gespeicherten Tabellenstatus. Nach 15 Minuten ohne Verifizierungsfortschritt kann „Fortsetzen“ einen veralteten persistenten Claim per ETag wiederaufnehmen. Häufige GETs starten keine weitere Blob-Prüfung.
- Limiter-Startfehler: `RateLimiting:Enabled` muss `true` bleiben; Policy-Limits und Zeitfenster müssen endliche positive Werte im validierten Bereich besitzen. Docker-Werte können in `.env`, Azure-Werte über `RateLimiting__...` und `Upload__...` gesetzt werden.
- Transfer 100%, aber Prüfung läuft: Browsermeldung ist nur `ClientReported`; Server prüft Blobexistenz/-größe/-typ/ETag/Content-Type und MP4-Header. Status bleibt `VERIFYING`, bis erfolgreich abgeschlossen.
- Unvollständige Upload-Blöcke: gleiche Datei mit `Fortsetzen` erneut wählen; bestätigte Block-IDs werden erneut abgefragt und HTTP-Retries sind konfigurierbar.
- HTTP-Status/Bloboperation fehlen: TLS verschlüsselt HTTP-Metadaten; PcapToLLM kennzeichnet Sichtbarkeit unbekannt und leitet keine Operation ab.
- Zero Window: zunächst nur Empfangsfenster-Signal. Mit `tcp-windows` Phasendauer und Richtung auswerten, dann zeitlich korrelierte Host-/Container- und Storage-Metriken erfassen; keine Ursache aus dem Fenster allein behaupten.
- Docker nicht erreichbar: `docker stats --no-stream` und Compose-Benchmark sind nicht verfügbar; bestehende Datenvolumes nicht löschen.
- HTTPS-SAS funktioniert lokal nicht: Compose-Azurite nutzt HTTP und setzt Storage:Sas:RequireHttps=false. Diese Einstellung nur für lokale Loopbackentwicklung; Azure/Produktion muss HTTPS erzwingen.
- Benchmark-SAS abgewiesen: ausschließlich Loopback/Azurite und eigens angelegtes `rvp-benchmark-*` Blob verwenden.

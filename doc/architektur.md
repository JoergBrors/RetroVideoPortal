# Architektur 0.1.0

Uploadfortschritt wird als `ClientReported` mit Drosselung in Azure Table aktualisiert. Der tatsächliche Abschluss erfordert serverseitige Blobprüfung. Upload-ID ist die deterministische Versionskennung für sichere Wiederholbarkeit. Upload-/Download- und Playbackdaten laufen weiterhin direkt zwischen Browser und Blob Storage; das Portal verarbeitet nur Autorisierung, Status und Telemetrie. Ausführliche Netzwerk-, Streaming- und SAS-Entscheidungen stehen unter `docs/`.

```text
Browser / externer Player
    │ HTTPS im Produktivbetrieb; lokal HTTP auf Loopback
    ▼
ASP.NET Core Razor Pages ── Identity ── SQLite (Konten, Rollen)
    ├── Uploadkoordination ── kurzlebige SAS ── privater Blob-Storage
    ├── Freigabe/OTP ── Azure Table Storage (Videos, Upload-/Wiedergabesitzungen, Freigaben, Codes, Belege)
    ├── Player-Heartbeat ── Azure Table Storage (zusammengefasste Zeitbereiche/Status)
    └── SMTP localhost ── Mailpit (.test only)
```

## Schichten

- `RetroVideoPortal.Core`: Domänenmodelle, Stati und Port-Interfaces.
- `RetroVideoPortal.Infrastructure`: SQLite Identity-Kontext, Azure Table/Blob Adapter, HMAC/Token- und SMTP-Implementierung.
- `RetroVideoPortal.Web`: Razor UI, Authentifizierung/Autorisierung, Endpunkte, Healthcheck und Composition Root.
- `RetroVideoPortal.Tests`: MP4-Prüfung, Ticketgültigkeit und Einmalverbrauch.

## Vertrauensgrenzen

Aktualisierung zur SAS-Implementierung: neuer Uploadpfad {upload-id}/source.mp4, Upload-SAS mit Create/Write und 30 Minuten Laufzeit (höchstens 120 Minuten ab Start), FINALIZING-Status, ETag-bedingte Storage-Kopie und Cleanup nach SAS-Ablauf plus Retention. Download-SAS wird getrennt von Streaming-SAS ausgestellt und ist Read-only. Bestandscontainer bleiben aus Migrationsschutz erhalten. Maßgebliche Details: [SAS-Sicherheit](../docs/SAS_SECURITY.md) und [ADR-018](../docs/ADR/ADR-018-sas-und-immutable-video-versions.md).

Der Browser erhält ein befristetes Schreib-SAS nur für ein Temp-Blob. Der Server prüft Blob-Eigenschaften und einen begrenzten Header-Range, übernimmt anschließend die Blöcke serverseitig in den privaten Mediencontainer und überträgt keine komplette Videodatei durch den Portalprozess. Share-Link und OTP sind getrennt. Nach OTP erhält der Empfänger ein geschütztes Sitzungsticket und ein kurzlebiges Read-SAS. Browserplayer und externe Player lesen Video-Bytes direkt aus Blob Storage; der Portal-Backend-Endpunkt transportiert keine Videodaten. Heartbeats speichern zusammengefasste clientgemeldete Played-/Buffered-Ranges. Diese Daten sind manipulierbare Player-Telemetrie, keine Download- oder Identitätsbestätigung.

Beim lokalen Shared-Key-Modus bleibt ein SAS bis zum Ablauf nutzbar, auch nach Freigabewiderruf. Im Azure-Entra-Modus verwendet das Portal User Delegation SAS; Admins können die Delegation-Keys widerrufen und beide Account Keys rotieren. Azure kann den Key-Widerruf kurz zwischenspeichern. Das Portal blockiert zusätzlich neue Wiedergabesitzungen und Erneuerungen.

SQLite und Azure Table/Blob bilden keine gemeinsame Transaktion. Fehlerpfade und verwaiste Uploaddaten werden bereinigt, aber ein vollständig atomarer Cross-Store-Commit ist nicht garantiert. Die lokale Compose-Umgebung bildet den Adapterpfad mit Azurite/Mailpit ab. Für Azure kann der Adapter Managed Identity oder zertifikatsbasierte Entra-App-Anmeldung und User Delegation SAS nutzen. Azure-RBAC, CORS, Revocation und echte Cloud-Kompatibilität müssen in der Zielsubscription konfiguriert und abgenommen werden.

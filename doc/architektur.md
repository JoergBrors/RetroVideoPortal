# Architektur 0.1.0

```text
Browser / externer Player
    │ HTTPS im Produktivbetrieb; lokal HTTP auf Loopback
    ▼
ASP.NET Core Razor Pages ── Identity ── SQLite (Konten, Rollen, Upload-Sitzungen)
    ├── Uploadkoordination ── kurzlebige SAS ── privater Blob-Storage
    ├── Freigabe/OTP ── Azure Table Storage (Videos, Freigaben, Codes, Belege)
    ├── Streaming-Proxy ── privater Blob-Storage (Range, Widerrufsprüfung)
    └── SMTP localhost ── Mailpit (.test only)
```

## Schichten

- `RetroVideoPortal.Core`: Domänenmodelle, Stati und Port-Interfaces.
- `RetroVideoPortal.Infrastructure`: SQLite Identity-Kontext, Azure Table/Blob Adapter, HMAC/Token- und SMTP-Implementierung.
- `RetroVideoPortal.Web`: Razor UI, Authentifizierung/Autorisierung, Endpunkte, Healthcheck und Composition Root.
- `RetroVideoPortal.Tests`: MP4-Prüfung, Ticketgültigkeit und Einmalverbrauch.

## Vertrauensgrenzen

Der Browser erhält ein befristetes Schreib-SAS nur für ein Temp-Blob. Der Server validiert und kopiert erst dann in den privaten Mediencontainer. Share-Link und OTP sind getrennt. Nach OTP erhält der Empfänger ein kurzlebiges Ticket; `/watch` prüft Freigabestatus bei jedem Range-Request und reicht Bytes aus dem privaten Container durch. Ein externer Player-Link ist ein kurzlebiger Bearer-Token und darf nicht als dauerhaftes CDN-URL verstanden werden.

SQLite und Azure Table/Blob bilden keine gemeinsame Transaktion. Fehlerpfade und verwaiste Uploaddaten werden bereinigt, aber ein vollständig atomarer Cross-Store-Commit ist nicht garantiert. Die lokale Compose-Umgebung bildet den geplanten Adapterpfad mit Azurite/Mailpit ab; tatsächliche Azure-Cloud-Kompatibilität muss separat abgenommen werden.

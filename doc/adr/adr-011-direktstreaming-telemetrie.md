# ADR-011 — Direkte Videowiedergabe und Telemetrie

**Status:** Implementiert; Azure-Cloudbetrieb benötigt Subscription-RBAC, CORS und Zielumgebungsprüfung
**Datum:** 2026-12-12

## Entscheidung

Nach OTP wird eine Wiedergabesitzung in Azure Table Storage angelegt. Der Empfänger erhält ein HttpOnly-Data-Protection-Ticket und eine kurzlebige, blobbezogene Read-SAS. HTML5-Player und externe Player beziehen Bytes direkt aus privatem Blob Storage; Range Requests umgehen das Portal. Das Backend erfasst konfigurierte Heartbeats (Standard 10 Sekunden), dedupliziert Sequenzen und speichert begrenzte zusammengeführte Played-/Buffered-Ranges. SAS-Erneuerungen prüfen Share, Empfängerticket, Sitzung und Video-Version erneut. Browsertelemetrie erhält die Quelle `ClientReported` und beweist weder Byteübertragung noch vollständige Wiedergabe.

Ein Widerruf verhindert neue Sitzungen und SAS-Erneuerungen. Bereits ausgegebene SAS-URLs bleiben technisch bis zum Ablauf gültig; Standardlaufzeit 15 Minuten, höchstens bis zum Share-Ablauf. Ein exakter Downloadstatus ist beim nativen Streaming unbekannt.

## Konsequenzen und Grenzen

- Azure Table speichert PlaybackSessions partitioniert pro Share; UploadSessions sind nach Owner partitioniert. ETag-Schreibschutz verhindert verlorene parallele Heartbeats.
- MP4-Range-Streaming hängt von Containerindex und Browsercodecs ab. Der Portalprozess leitet keine vollständigen Videos weiter.
- Azure User Delegation SAS ist über Managed Identity oder zertifikatsbasierte Entra-App-Anmeldung implementiert. Azure Storage Diagnostics und Cloud-Abnahme bleiben offen.
- Lokale Azurite-/Browserintegration und reale Geräte-/Azure-Kompatibilität müssen separat abgenommen werden.

# Rate Limits und Uploadstatus

## Konfiguration

ASP.NET-Core-Options validieren Limits beim Start. `RateLimiting:Enabled` muss `true` bleiben; der globale Schutz lässt sich nicht über Konfiguration abschalten. Alle Richtlinien sind Fixed-Window-Limits ohne Warteschlange. Authentifizierte APIs partitionieren nach stabiler Identity-Benutzer-ID, anonyme Endpunkte nach `RemoteIpAddress`. Weitergeleitete Header wie `X-Forwarded-For` werden aktuell nicht verwendet. Ein Proxy muss erst ausdrücklich als vertrauenswürdig konfiguriert werden, bevor solche Header ausgewertet werden.

Die Startwerte stehen in `src/RetroVideoPortal.Web/appsettings.json`. Docker Compose kann sie über `.env` überschreiben. In Azure können die entsprechenden ASP.NET-Core-Umgebungsvariablen verwendet werden, zum Beispiel `RateLimiting__UploadStatus__PermitLimit=60` und `Upload__ProgressReportIntervalMs=3000`. Ungültige Werte verhindern den Start.

| Policy | Startlimit | Partition / Verwendung |
|---|---:|---|
| Login | 5 / Minute | IP; nur Login-POSTs. Identity sperrt zusätzlich ein Konto nach fünf Fehlversuchen für 15 Minuten. |
| OTP-Verifizierung | 5 / Minute | IP; zusätzlich höchstens fünf falsche Versuche pro Challenge. |
| E-Mail-Versand | 5 / Minute | Uploader-Benutzer; anonyme Codeanforderungen zusätzlich per IP und persistent höchstens einmal pro Minute je Freigabe. |
| SAS-Ausstellung | 20 / Minute | Uploader-Benutzer, separates POST vom Sitzungsstart. |
| Upload-Initialisierung | 10 / Minute | Uploader-Benutzer. |
| Upload-Fortschritt | 60 / Minute | Uploader-Benutzer; Browser sendet standardmäßig höchstens alle 3 Sekunden, also höchstens 20 reguläre Updates pro Minute. |
| Upload-Status | 60 / Minute | Uploader-Benutzer; nur während der serverseitigen Prüfung, mit Intervallen von 2, 3, 5, 8 und danach 15 Sekunden. |
| Upload-Finalisierung | 10 / Minute | Uploader-Benutzer; separates Budget, Statusabfragen verbrauchen es nicht. |
| Playback-Telemetrie | 30 / Minute | IP, da Empfänger anonym sind; die Session-ID allein ist kein sicherer Partition-Schlüssel. |
| Allgemeine API | 120 / Minute | Benutzer oder IP. |
| Globaler Schutz | 1.200 / Minute | IP, unabhängig von Einzelrichtlinien. |

Die Rate-Limiter laufen pro Portalprozess. Bei mehreren App-Service-Instanzen sind sie kein gemeinsamer verteilter Zähler; die globale, IP-basierte Begrenzung bleibt je Instanz aktiv. Für die aktuelle Einzelinstanz-Demo wird kein zusätzlicher Verteiler eingeführt.

## Upload-Routen

| Methode und Route | Zweck und Frequenz | Authentifizierung / Limit | Auswirkungen |
|---|---|---|---|
| `POST /api/uploads/start` | Sitzung einmal je Upload oder Wiederaufnahme | Uploader, Antiforgery, UploadInitialization | Erstellt oder lädt nur persistente Sitzungsdaten. |
| `POST /api/uploads/{id}/sas` | SAS für den temporären Blob, je Start/Wiederaufnahme | Uploader, Antiforgery, SasCreation | Upload-ID wird im Owner-Partition-Lookup geprüft. |
| `PUT` an Blob `?comp=block` | Direkte Blockübertragung, parallele Blöcke | Blob-SAS, Azure/Azurite-Limit | Kein Portal-Request und kein Portalvideotransport. |
| `PUT` an Blob `?comp=blocklist` | Commit der Blockliste, einmal nach allen Blöcken | Blob-SAS, idempotenter Commit derselben Block-IDs | Bei Storage-429 wird nur der Commit beziehungsweise derselbe Block wiederholt. |
| `POST /api/uploads/{id}/progress` | Aggregierter Fortschritt, höchstens alle 3 Sekunden | Uploader, Antiforgery, UploadProgress | ClientReported; ändert keine serverseitige Verifizierung. |
| `POST /api/uploads/{id}/complete` | Unmittelbar nach erfolgreichem Blob-Commit; bei Wiederaufnahme oder begrenztem Recovery erneut | Uploader, Antiforgery, UploadFinalize | Idempotent; eigener Policy-Zähler, führt die kontrollierte Verifizierung aus. |
| `GET /api/uploads/{id}/status` | Nur bei `VERIFYING`, sequenziell/adaptiv | Uploader, UploadStatus | Liest den gespeicherten Tabellenstatus und ruft Blob Storage nicht auf. |
| `DELETE /api/uploads/{id}` | Expliziter Abbruch, höchstens bei nicht finalisiertem Upload | Uploader, Antiforgery, GeneralApi | Kein Videotransport durch das Portal. |

Login und OTP verwenden getrennte Richtlinien. `recipient-code` wählt für die Razor-Handler `RequestCode` die E-Mail-Policy, für `VerifyCode` die OTP-Policy und für Seitenaufrufe die allgemeine Policy. Sitzungs- oder Upload-IDs aus einer anonymen URL werden nicht als alleiniger Limiter-Schlüssel verwendet.

## 429-Diagnose und Wiederholung

Portal-Limiter-Antworten enthalten `X-RateLimit-Policy` und `Retry-After`; Logs erhalten Route-Template, Methode, Policy, Korrelations-ID, bereinigte Upload-ID und Komponente. Bei serverseitigen Azure-429 während der Finalisierung wird `X-RateLimit-Component: AzureBlobStorage` gesetzt und der Storage-`Retry-After` weitergegeben, sofern vorhanden. Direkte Blobantworten kommen vom Blob-Endpunkt und können Azure-Request-IDs oder Storage-Fehlercodes enthalten. Der Portalcode kann sie nicht als ASP.NET-Limit ausgeben.

Der Browser beachtet `Retry-After` als Sekundenwert oder HTTP-Datum. Ohne Header greift begrenztes exponentielles Backoff mit Jitter. 429 und 5xx auf idempotente Fortschritts-, Status- und Finalisierungsaufrufe werden höchstens fünfmal automatisch wiederholt. SAS-/Sitzungserstellung wird bei Portal-429 wiederholt (das Limit lehnt vor Ausführung ab), bei unklarem 5xx dagegen nicht blind erneut initialisiert. Ein Portal-429 löst nie eine Wiederholung der vollständigen Videoübertragung aus. Storage-Blockwiederholungen verwenden dieselben Block-IDs und berücksichtigen `Retry-After` beziehungsweise `x-ms-retry-after-ms`.

Keine SAS-URL, Query-Strings, Cookies, Passwörter, OTPs, Authorization-Header oder Storage Keys protokollieren. Beim erneuten PCAPNG-Mitschnitt Route und Antwortheader auswerten, aber SAS-Query und vollständige URLs aus jeder Ausgabe entfernen.

## Client-Polling und Neustart

Während Blockübertragung wird nicht zusätzlich der Sitzungsstatus abgefragt. Lokale GUI-Updates bleiben sofortig; eine einzige laufende Fortschrittsanfrage sendet den jeweils neuesten aggregierten Wert. Nach Blob-Commit wird Finalisierung direkt angefordert. Nur bei `202 VERIFYING` beginnt ein sequenzieller Controller mit adaptivem Polling; er pausiert in Hintergrundtabs und stoppt bei Abschluss, Fehler, Abbruch oder Seitenwechsel.

`VerificationStartedUtc` und `VERIFYING` werden im Azure-Tabelleneintrag persistent gespeichert. Ein gehosteter Recovery-Dienst sucht einmal pro Minute höchstens zehn abgelaufene Verifizierungsclaims. Nach 15 Minuten ohne Fortschritt darf er oder eine erneute Finalisierungsanfrage einen veralteten Claim per ETag übernehmen. Ein vorhandener deterministischer Zielblob wird geprüft und wiederverwendet, sodass ein Prozessabbruch nach Blobkopie, aber vor `COMPLETED`, keinen erneuten Blobupload benötigt. Status-GETs lösen keine erneute Blobprüfung aus.

Server-Sent Events oder SignalR werden in 0.1 nicht verwendet. Für den lokalen App-Service-F1-Zielbetrieb bleiben adaptive Polling-Aufrufe einfacher und ressourcenschonender; Push kann später anhand realer Polling-/429-Metriken neu bewertet werden.

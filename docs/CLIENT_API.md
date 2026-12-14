# Gemeinsame Client- und Upload-API

## Browser: `window.RVP` (`wwwroot/js/rvp-common.js`)

Gemeinsame Hilfen für alle Seiten; `upload.js` und `rvp-recorder.js` nutzen sie, statt eigene Kopien zu führen.

| Funktion | Zweck |
|---|---|
| `RVP.$`, `csrfToken()`, `readResponse()` | DOM-Zugriff, Antiforgery-Token, tolerantes JSON-Lesen |
| `parseRetryAfterValue()`, `retryAfterMs()`, `backoffMs()`, `delay()` | `Retry-After` (Sekunden/Datum, `x-ms-retry-after-ms`), Backoff mit Jitter, abbrechbare Wartezeit |
| `createPortalClient({ getSettings, onConnection, onNotice })` → `{ request, post }` | Portal-Aufrufe. Wiederholt nur Portal-429 (mit `X-RateLimit-*`-Header) und 5xx, respektiert `Retry-After`. Ein Portal-429 startet nie einen Blob-Upload neu. |
| `formatBytes()`, `formatDuration()` | Anzeige |

## Browser: Videorecorder (`wwwroot/js/rvp-recorder.js`)

- `RVP.recorder.create({ source: 'camera'|'screen', audio, facingMode, maxSeconds, onState, onTick, onStream, onEnded })` liefert `start()`, `pause()`, `resume()`, `stop()` (→ `File`), `cancel()`.
- `RVP.recorder.unsupportedReason(source)` / `pickMimeType()` prüfen die Unterstützung.
- Aufgenommen wird **ausschließlich MP4** (Server akzeptiert nur MP4); ohne MP4-Unterstützung wird nicht auf WebM ausgewichen, sondern ein Hinweis angezeigt.
- Ergebnis: `File` `aufnahme-<Zeitstempel>.mp4`. Die Upload-Seite erhält sie über das Dokument-Event `rvp:file-recorded` (`detail.file`) und nutzt den normalen SAS-Blockupload. Bis „Upload starten“ wird nichts übertragen.
- Grenzen: Aufnahme liegt im Browser-Arbeitsspeicher (Standardlimit 60 Minuten); Browser liefern fragmentiertes MP4 (Springen im Player kann eingeschränkt sein); getUserMedia braucht HTTPS oder localhost.

## Server: Gruppe `/api/uploads`

Alle Upload-Endpunkte hängen an `app.MapGroup("/api/uploads")` in `Program.cs`. Ein gemeinsamer Endpoint-Filter erzwingt Uploader-Rolle, aktiven Benutzer und für schreibende Methoden die CSRF-Prüfung. Rate-Limit-Policies bleiben pro Endpunkt getrennt (`upload-initialization`, `sas-creation`, `upload-progress`, `upload-finalize`, `upload-status`, `general-api`); das globale Limit bleibt aktiv.

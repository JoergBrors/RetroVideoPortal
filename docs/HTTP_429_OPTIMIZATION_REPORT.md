# Bericht: HTTP 429 und Uploadstatus

## Ergebnis der Quellcodeanalyse

Der bisherige Portalcode registrierte `upload-api` als Fixed-Window-Limiter mit 30 Requests pro Minute und Partition nach authentifizierter Benutzer-ID (Fallback IP). Alle fünf Upload-Endpunkte verwendeten denselben Zähler: Start, Fortschritt, Finalisierung, Status-GET und Abbruch. Der Browser meldete Fortschritt mindestens einmal pro Sekunde und pollte Status per `setInterval` alle zwei Sekunden, während der Finalisierungsrequest noch lief. Die Statusantworten wurden nicht konsequent abgewartet; Finalisierung und Fortschrittsmeldung konnten gleichzeitig eintreffen.

Die gemeinsame 30er-Policy ist eine plausible Portalursache für die historischen 429s. Die übermittelte Auswertung nennt 31 POST, 17 GET und 17 Antworten mit Status 429. Die Original-PCAPNG-Datei und Response-Header (insbesondere `X-RateLimit-Policy`, `Server`, `x-ms-error-code` und Azure-Request-ID) standen nicht zur Verfügung. Deshalb ist die Quelle **nicht abschließend bestätigt**; Azure Blob/Azurite bleibt eine mögliche weitere Quelle. Die bestehende Empfänger-Code-Policy war 60 Requests/10 Minuten/IP; die Playback-Policy war 1.200/5 Minuten/IP. Login hatte kein ASP.NET-Rate-Limit, aber Identity-Kontosperre nach fünf Fehlversuchen. OTP hatte zusätzlich maximal fünf falsche Versuche pro Challenge und einen persistenten Mindestabstand von einer Minute für Codeanforderungen.

Die übrigen Capturezahlen, die nicht zur Herkunft des 429 passen, sind ebenfalls nicht als Ursachenbeleg verwendet. Direkte Block-Uploads gehen an Blob Storage und passieren die Portal-Rate-Limiter nicht.

## Neue Konfiguration

Die komplette Matrix, Partitionen und Environment-Overrides stehen in [RATE_LIMITING.md](RATE_LIMITING.md). Es bestehen getrennte Richtlinien für Login (5/min/IP), OTP (5/min/IP plus Challenge-Zähler), E-Mail (5/min/Benutzer; anonyme Codeanforderungen pro IP plus persistent pro Freigabe), SAS (20/min/Benutzer), Initialisierung (10/min/Benutzer), Fortschritt (60/min/Benutzer), Status (60/min/Benutzer), Finalisierung (10/min/Benutzer), Playback (30/min/IP) und allgemeine API (120/min/Benutzer oder IP). Zusätzlich gilt ein globales 1.200/min/IP-Limit. `RateLimiting:Enabled=false` wird durch Optionsvalidierung abgelehnt; Login- und OTP-Schutz bleiben an.

Uploadwerte: Fortschrittsmeldung 3.000 ms, Statusgrundwert 5.000 ms, Verifizierungspolling 2.000 ms mit 3/5/8/15 Sekunden Backoff, maximal fünf Wiederholungen, 1.000 ms exponentielle Basis, höchstens 30.000 ms lokales Retry-Backoff und 900 Sekunden Recovery-Fenster. `Retry-After` als Sekundenwert oder HTTP-Datum wird ohne Kürzung auf das lokale Maximum beachtet.

## Verhalten und Architekturänderungen

- Sitzungsinitialisierung und SAS-Ausstellung sind getrennte authentifizierte POST-Routen mit getrennten Limits.
- Lokale GUI-Fortschrittsupdates bleiben unmittelbare Browserereignisse. Portalupdates aggregieren parallele Blockevents, schicken höchstens alle drei Sekunden den jüngsten Wert und erlauben höchstens eine laufende Fortschrittsanfrage je Upload.
- Kein Statuspolling während der Blockübertragung. Nach Blobcommit folgt sofort die idempotente Finalisierung. Ein sequenzieller Statuscontroller läuft nur für `VERIFYING`, mit adaptivem Intervall, Hintergrundtab-Pause und Stop bei Endstatus/Seitenwechsel.
- HTTP-429 nutzt begrenzte Wiederholungen mit `Retry-After` bzw. exponentiellem Backoff und Jitter. Portal-429 auf die Finalisierung kann keine Dateitransmission neu starten. Blobblock-Retry verwendet dieselbe Block-ID und wertet `Retry-After`/`x-ms-retry-after-ms` aus.
- `VerificationStartedUtc` ist persistent in Azure Table Storage. ETag-CAS begrenzt parallele Finalisierer; ein gehosteter Recovery-Dienst scannt alle 60 Sekunden höchstens zehn mindestens 15 Minuten alte Claims und nimmt sie auch ohne offenen Browser wieder auf. Existiert die finale deterministische Version bereits, wird sie geprüft und wiederverwendet, auch wenn ein Prozess nach dem Löschen des temporären Blobs vor dem Speichern von `COMPLETED` beendet wurde.
- Status-GET liest den gespeicherten Tabellenstatus und ruft Blob `GetProperties` nicht auf. Videobytes bleiben direkte Browser-zu-Blob-Daten.
- Strukturierte Logs nennen 429-Policy/Komponente und Verifizierungsereignisse, ohne Tokens oder Query-Strings zu speichern. Weitergeleitete IP-Header werden mangels Trusted-Proxy-Konfiguration nicht ausgewertet.
- SSE/SignalR wurde nicht eingeführt; sequenzielles Polling benötigt für 0.1 keinen zusätzlichen Dienst.

## Anfragezahlen und Messwerte

| Kennzahl | Vorheriger Capture / Code | Nach Änderung |
|---|---|---|
| HTTP POST | Captureauswertung: 31 (Methode/Hostzuordnung nicht mit Original-PCAP überprüfbar) | Nicht gemessen. Entwurf: 1 Initialisierung + 1 SAS + bis zu 20 Fortschrittsmeldungen je Minute + 1 Finalisierung; Zahl hängt von Upload- und Prüfzeit ab. |
| HTTP GET | Captureauswertung: 17; altes Statuspolling alle 2 s | Nicht gemessen. Kein Polling während Upload; während Prüfung 2/3/5/8/15 s sequenziell. |
| HTTP 429 | Captureauswertung: 17; Quelle unbestätigt | Nicht gemessen; Ziel 0 unter normalen lokalen Bedingungen. |
| Progress-Meldungen | Alte Clientkonfiguration mindestens etwa 1/s; Capture zählte nicht sicher nur diese Route | Konfiguriert max. 20/min/Upload; tatsächlicher Lauf nicht gemessen. |
| Statusabfragen / Overlap | `setInterval(2 s)`, überlappende GET möglich | Sequenziell, höchstens eine gleichzeitig; nach Upload nicht gepollt. Livezahl nicht gemessen. |
| Blob-`GetProperties` | Aus dem Capture nicht zuverlässig ablesbar | Status-GETs: 0; je tatsächlicher Finalisierung nur die erforderlichen Prüfschritte. Zahl nicht instrumentiert gemessen. |
| Uploaddauer / Verifizierungsdauer / Commit→COMPLETED | Vorhandener Bericht nennt ungefähr 39,66 s Transferphase, jedoch keine verifizierungsgenaue Endzeit | Nicht gemessen; kein nachträglicher Referenzupload. |
| Videopayload über Portal | Codearchitektur: direkte Blob-Übertragung | 0 Byte gemäß Architektur; kein neuer Netzwerkmitschnitt zum Nachweis ausgeführt. |

Die POST-Projektion ist nur eine Beschreibung des Clientdesigns, kein Messergebnis. Azure-Block-`PUT`s laufen außerhalb des Portals und sind darin nicht enthalten.

## Geänderte Dateien

- `src/RetroVideoPortal.Web/Program.cs`, `appsettings.json`, Diagnostics/RateLimitSettings.cs
- Upload-Routen und `src/RetroVideoPortal.Infrastructure/Storage/UploadCoordinator.cs`, `BlobVideoStorage.cs`, `UploadRuntimeSettings.cs`
- `src/RetroVideoPortal.Core/PortalModels.cs`, `src/RetroVideoPortal.Infrastructure/Persistence/TablePortalStore.cs`
- `src/RetroVideoPortal.Web/wwwroot/js/upload.js`, Uploadseite/Razor Login-/Empfängerseiten
- `docker-compose.yml`, `.env.example`, Tests und Betriebs-/ADR-Dokumentation

## Verifikation

- Bestanden: `dotnet build src/RetroVideoPortal.Web/RetroVideoPortal.Web.csproj --no-restore` (0 Fehler).
- Bestanden: `dotnet test tests/RetroVideoPortal.Tests/RetroVideoPortal.Tests.csproj --no-restore` (21 Tests).
- Bestanden: `node --check src/RetroVideoPortal.Web/wwwroot/js/upload.js`.
- Die im Report ausgewiesenen neuen Unit-Tests validieren Retry-/Pollkonfigurationsgrenzen und die Persistenz von `VerificationStartedUtc`.
- `NU1900` erschien, da NuGet-Sicherheitsmetadaten aus dem Netz nicht erreichbar waren; Tests und Build liefen aus vorhandenem Restorecache.

## Nicht ausgeführt und verbleibende Risiken

Docker/Azurite-End-to-End, synthetischer 1-GiB-Upload mit vier parallelen Blöcken, mehrere gleichzeitige Uploads, HTTP-429-/HTTP-Datum-Integration, Portalneustarttest, kompletter Übergang `VERIFYING`→`COMPLETED`, nachträglicher PCAP, Anfragezähler und Zeitmessungen wurden nicht ausgeführt. Docker Engine war in dieser Umgebung nicht verfügbar. Damit ist der Recovery-Dienst samt Azure-Tabellenabfrage nicht mit einem laufenden Storage-Stack abgenommen.

Rate-Limiter-Zähler sind pro App-Instanz; mehrere Azure-Instanzen benötigen für instanzübergreifende Grenzwerte einen verteilten Limiter. Proxy-IP-Header bleiben bis zu expliziter Trusted-Proxy-Konfiguration unberücksichtigt. 900 Sekunden Recovery-Fenster sind ein Startwert, dessen Relation zur echten 1-GiB-Verifizierungsdauer noch zu messen ist. Push-Transport und externes Loadbalancing sind offen.

## Erneuter PCAPNG-Netzwerkmitschnitt

1. Nur lokal oder gegen ausdrücklich freigegebene Testinfrastruktur aufnehmen; synthetische Testdatei und Testkonto verwenden.
2. Im Browser die Portalrequests und direkten Blobrequests getrennt erfassen. Vorherigen und neuen Mitschnitt mit denselben Filter- und Capture-Punkten vergleichen.
3. Für Portal-429 `X-RateLimit-Policy` und `Retry-After` notieren. Für Blob-429 Blobhost, HTTP-Status, `x-ms-error-code`, `x-ms-request-id` und ggf. `Retry-After` feststellen. Header nur auswerten, nicht unbereinigt in einen Export kopieren.
4. Anzahl POST/GET/429, Progressroute, Statusroute, Block-`PUT`s, Zeit vom Commit bis `COMPLETED` und Verifizierungsdauer zählen. Serverlogs nach Korrelations-ID mit den Messungen abgleichen.
5. Vollständige SAS-URLs, Query-Strings, Cookies und Authentifizierungsinformationen aus PCAP, Screenshots, Shellausgaben und Analyzer-Export heraushalten. Die Originaldatei lokal und zugriffsgeschützt belassen; nur den redigierten Metadatenexport teilen.

Empfohlene erste Testmatrix: normaler Upload bei vier Blockrequests, längere Verifizierung, gezieltes Portal-429 auf Fortschritt/Status/Finalisierung mit Sekunden- und Datums-`Retry-After`, Wiederholung nach Seiten-/Portalneustart und ein zweiter gleichzeitiger Upload desselben Benutzers.

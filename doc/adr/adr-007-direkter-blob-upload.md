# ADR-007 — Direkter blockweiser Blob-Upload mittels SAS

**Status:** Implementiert für lokalen Entwurf; Azure Cloud noch offen
**Datum:** 2026-12-11

## Kontext

MP4-Dateien bis zum vorgeschlagenen 2-GiB-Limit sollen Desktop und Mobilgeräte verlassen können, ohne den ASP.NET-Core-Server als Bandbreiten-Proxy zu verwenden. Upload muss pausierbar/wiederaufnehmbar sein. ADR-002 setzt private Blob-Container und unveränderliche VideoVersionen voraus.

## Entscheidungsvorschlag

**Ergänzung 2026-12-13:** Startantwort konfiguriert Blockgröße, Parallelität, Retry, Backoff, Blocktimeout und Fortschrittsintervall. Browserbytes werden gedrosselt als `ClientReported` gespeichert. `TRANSFER_COMPLETED` löst serverseitiges Prüfen aus, es gilt nicht als Verifikation. Finalisierung verwendet Upload-ID als stabile Version-ID; Wiederholung liefert dieselbe verifizierte Version. Siehe [ADR-012](../../docs/ADR/ADR-012-upload-verifikation.md) und [Benchmarkanleitung](../../tools/benchmarks/README.md).

Portal authentifiziert und autorisiert jeden Start, prüft Kontingent/Limit, erzeugt zufällige Upload-ID/temporären Blob-Key und stellt eine minimal berechtigte, standardmäßig 60 Minuten gültige SAS aus. Browser lädt Block-Blobs direkt an Storage (8 MiB, Parallelität 4), wiederholt fehlgeschlagene Blöcke mit Backoff und erneuert ein abgelaufenes SAS über einen autorisierten Sitzungsstart. Portal prüft Sitzung, Größe, Block-Blob, Content-Type und begrenzten Containerheader, übernimmt gültige Datei per serverseitigem Block-zu-Block-Transfer mit Source-ETag-Bedingung unter neuem unveränderlichem Schlüssel. Upload-Sitzungen liegen in Table Storage; temporäre Daten und alte Sitzungsdatensätze werden regelmäßig bereinigt.

## Betrachtete Alternativen

- ASP.NET-Core-Proxy für komplette Datei: einfacher Autorisierungsweg, aber Serverbandbreite, Speicher und Ausfalllast steigen.
- Azure SDK browserseitig mit Portal-SAS: ausgewählt; klare direkte Übertragung, erfordert strenge SAS-, CORS- und Finalisierungslogik.
- Benutzerdelegierte Storage-Anmeldedaten: zu weitreichend und ungeeignet für Portal-Rollenmodell.

## Vorteile

- Große Bytes umgehen App-Server, geringer Serverdurchsatzbedarf.
- Block-Retry und Uploadfortschritt möglich.
- Temporäre von finalen Objekten trennbar.

## Nachteile

- SAS-Leck erlaubt Zugriff innerhalb der Rechte und Laufzeit.
- CORS und Storage-Fehlerbehandlung werden Teil der Client-/Ops-Komplexität.
- Resume-/Idempotenz- und Cleanup-Logik muss zusätzlich implementiert und getestet werden.

## Sicherheitsaspekte

Private Container, TLS, minimale Objekt-/Operation-SAS, kurze Laufzeit, kein List/Delete/Read soweit nicht zwingend, kein Token in Logs/Browserpersistenz, serverseitige Quoten vor Ausstellung und Finalisierung, zufällige Blob-Keys, serverseitige Eigentümerbindung, Malware-/Containerprüfung nach Risikoanalyse, begrenzte temporäre Retention, restriktive CORS-Origin(s). Direkte Blob-Calls dürfen keine Limits umgehen.

## Technische Einschränkungen

Blockgröße/Parallelität sind noch auf realen Telefonen zu messen. Browserabbruch kann lokale Dateiauswahl verlieren. SHA-256 wird nicht gespeichert, weil die aktuelle Integritätsprüfung keine vollständige Datei über den Backendprozess zieht. Lokal ist Azurite 3.38.0 festgelegt, damit Put Block From URL für große serverseitige Kopien verfügbar ist. Der Fehlerpfad aus Azurite 3.35.0 wurde diagnostiziert; eine erfolgreiche Wiederaufnahme der konkreten 1-GiB-Datei steht noch aus. Azure Cloud/CORS-Tests stehen aus. Azure Service-SAS verwendet noch Storage-Key-Zugriff.

## Auswirkungen auf andere Komponenten

Neue UploadSession-Entität/Endpoints; Blob-Temp- und Final-Container; Browseruploadclient; CORS-/Azurite-Konfiguration; Bereinigungsjob; Servervalidierung; neue E2E- und Storage-Tests; Dashboard für Uploadstatus.

## Offene Fragen

Temp-Retention; Hash-/Codecprüfer; Azure SDK-Version; SAS-Erneuerung; Uploadquoten je Benutzer. Eine feste Dateigrenze gibt es nicht; maßgeblich bleibt das verfügbare Benutzerkontingent.

## Akzeptanzkriterien

- Nur authentifizierter berechtigter Nutzer startet Upload; Limitprüfung greift vor SAS-Ausgabe.
- SAS ist auf einzelne temporäre Bloboperationen und definierte Laufzeit beschränkt; keine Secrets/Tokens in Logs.
- Abbruch/Retry/Resume funktioniert über bestätigte Blöcke; erneuter Abschluss bleibt idempotent.
- Unvollständiges, zu großes oder ungültiges Video wird nicht in freigegebene Version übernommen.
- Finalisierte Version ist unveränderlich; Freigabe referenziert nur finalisierte Version.
- Azurite- und Azure-CORS-Konfiguration lassen nur erwartete Portal-Origin(s) durch.
- Cleanup beseitigt abgelaufene Sitzungen und temporäre Daten.

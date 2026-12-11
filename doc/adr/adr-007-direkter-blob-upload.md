# ADR-007 — Direkter blockweiser Blob-Upload mittels SAS

**Status:** Proposed · Freigabe ausstehend
**Datum:** 2026-12-11

## Kontext

MP4-Dateien bis zum vorgeschlagenen 2-GiB-Limit sollen Desktop und Mobilgeräte verlassen können, ohne den ASP.NET-Core-Server als Bandbreiten-Proxy zu verwenden. Upload muss pausierbar/wiederaufnehmbar sein. ADR-002 setzt private Blob-Container und unveränderliche VideoVersionen voraus.

## Entscheidungsvorschlag

Portal authentifiziert und autorisiert jeden Start, prüft Kontingent/Limit, erzeugt zufällige Upload-ID/temporären Blob-Key und stellt eine minimal berechtigte, maximal 60 Minuten gültige SAS aus. Browser lädt Block-Blobs direkt an Storage (Vorschlag: 8 MiB, Parallelität 4), wiederholt fehlgeschlagene Blöcke und meldet Abschluss. Portal prüft Sitzung, Bytezahl, Container/Codec und Integrität, übernimmt gültige Datei unter neuem unveränderlichem Schlüssel. Temporäre Bereiche werden regelmäßig bereinigt. Werte konfigurierbar.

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

Blockgröße/Parallelität sind Vorschläge und auf realen Telefonen zu messen. Browserabbruch kann lokale Dateiauswahl verlieren. SAS-Ablauf bei langem Upload benötigt geregelte Erneuerung. Azurite muss CORS/Blockpfad abdecken. Exakte SAS-Rechte und Azure SDK/API sind bei Implementierungsfreigabe gegen aktuelle Storage-Versionen zu prüfen.

## Auswirkungen auf andere Komponenten

Neue UploadSession-Entität/Endpoints; Blob-Temp- und Final-Container; Browseruploadclient; CORS-/Azurite-Konfiguration; Bereinigungsjob; Servervalidierung; neue E2E- und Storage-Tests; Dashboard für Uploadstatus.

## Offene Fragen

Grenze 2.000.000.000 Bytes vs. 2 GiB; Temp-Retention; Hash-/Codecprüfer; Azure SDK-Version; SAS-Erneuerung; Uploadquoten je Benutzer.

## Akzeptanzkriterien

- Nur authentifizierter berechtigter Nutzer startet Upload; Limitprüfung greift vor SAS-Ausgabe.
- SAS ist auf einzelne temporäre Bloboperationen und definierte Laufzeit beschränkt; keine Secrets/Tokens in Logs.
- Abbruch/Retry/Resume funktioniert über bestätigte Blöcke; erneuter Abschluss bleibt idempotent.
- Unvollständiges, zu großes oder ungültiges Video wird nicht in freigegebene Version übernommen.
- Finalisierte Version ist unveränderlich; Freigabe referenziert nur finalisierte Version.
- Azurite- und Azure-CORS-Konfiguration lassen nur erwartete Portal-Origin(s) durch.
- Cleanup beseitigt abgelaufene Sitzungen und temporäre Daten.

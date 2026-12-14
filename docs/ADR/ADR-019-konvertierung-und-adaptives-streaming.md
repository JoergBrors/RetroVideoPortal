# ADR-019: Codec-Prüfung, Konvertierung und adaptives Streaming

- Status: Entwurf (Proposed) · keine Umsetzung, keine Freigabe
- Datum: 2026-12-14
- Ergänzt: [ADR-010 Videoformate](../../doc/adr/adr-010-videoformate.md), [ADR-013](ADR-013-streaming-und-sas.md), [ADR-018](ADR-018-sas-und-immutable-video-versions.md)

## Ausgangslage

- Der Upload akzeptiert MP4 (`ftyp`-Marke). Der Codec wird nicht geprüft. Eine MP4 mit HEVC oder ProRes wird gespeichert, kann aber beim Empfänger schwarz bleiben.
- Wiedergabe ist progressiv: ein Blob, HTTP-Range, feste Qualität, keine Bitratenanpassung.
- Es gibt keine Konvertierung. Der Browser-Recorder erzeugt MP4, aber ohne garantiertes H.264/AAC.
- Randbedingungen aus `AGENTS.md`: Das Portal transportiert keine Videodaten. SAS ist blobgebunden, minimal und kurz gültig. Neue Azure-Ressourcen, Deployments und Datenmigration brauchen ausdrückliche Freigabe. Finale Blobs werden nie durch Upload-Cleanup gelöscht.

Messwerte zu Dateigrößen, Transkodierdauer oder Kosten liegen nicht vor. Aussagen dazu unten sind Hypothesen.

## Entscheidungsvorschlag (gestaffelt, jede Stufe einzeln freizugeben)

### Stufe 1: Codec-Prüfung (ohne Konvertierung)

- Ziel-Profil: H.264 (High Profile, Level ≤ 4.1, 8 Bit, yuv420p) und AAC-LC; `moov` am Dateianfang (faststart) ist erwünscht.
- Die Prüfung liest nur den bereits geprüften 64-KiB-Header bzw. einen begrenzten Bereich (Range-Read) und parst `moov/trak/stsd` (Codec-Kennung `avc1`/`avcC`, `mp4a`). Kein Download der Gesamtdatei.
- Ergebnis wird an der Videoversion gespeichert (z. B. `VideoCodec`, `AudioCodec`, `FastStart`). Nicht unterstützte Codecs werden vor Freigabe mit klarer Meldung abgewiesen (HTTP 400, `VALIDATION_FAILED`). Liegt `moov` hinter dem Bereich, wird ein größerer begrenzter Bereich nachgelesen; scheitert das, gilt die Datei als nicht prüfbar.
- Der Parser ist begrenzt (Größen-, Tiefen-, Zeitlimit), weil er untrusted Eingaben liest.

### Stufe 2: Konvertierung per Worker (nur nach Freigabe)

- Eigener Worker (ffmpeg), getrennt vom Webportal, nicht privilegiert, mit CPU-, RAM-, Zeit- und Plattenlimit und ohne Netzzugriff außer Storage.
- Eingabe: Quell-Version über eine kurze Lese-SAS (eine Blob). Ausgabe: neue, unveränderliche Version im finalen Container (ADR-018), Ziel `h264/aac`, faststart. Die Quelle bleibt unverändert und wird nie überschrieben.
- Auslöser: Upload eines nicht unterstützten Containers/Codecs (z. B. MOV, HEVC) oder explizite Anforderung. Zustände der Version: `Queued`, `Transcoding`, `Ready`, `Failed`; Fehlgeschlagene Jobs geben nichts frei.
- Die Warteschlange liegt in der bestehenden Tabellen-/Queue-Infrastruktur des Storage-Kontos (kein neuer Dienst nötig, soweit verfügbar).
- Das Portal transportiert weiterhin keine Videodaten; der Worker liest und schreibt ausschließlich Storage.

### Stufe 3: Adaptives Streaming (HLS) (nur nach Freigabe)

- Der Worker erzeugt zusätzlich mehrere Qualitätsstufen (Hypothese: 1080p/720p/480p, je H.264/AAC), CMAF/fMP4-Segmente von 4–6 s und ein Master-/Variantenmanifest.
- Der Empfänger-Player nutzt `hls.js` (Safari nativ). Ist keine adaptive Variante verfügbar, bleibt der progressive MP4-Pfad der Fallback.
- Zugriffsschutz (zwei Optionen, in Stufe 3 zu entscheiden):
  - **A: Portal-signiertes Manifest.** Das Portal liefert das Manifest und ersetzt jede Segment-URL durch eine kurz gültige, blobgebundene Lese-SAS. Passt zu ADR-018 (minimal, pro Blob). Nachteil: viele SAS, Manifest-Neuerzeugung bei Erneuerung, Last auf dem Portal (Manifest ist klein, keine Videodaten).
  - **B: Verzeichnis- oder Container-SAS (nur Read).** Wenige URLs, einfacher Player. Setzt einen Speicher mit hierarchischem Namespace (Verzeichnis-SAS) oder einen eigenen Container pro Video voraus und widerspricht dem blobgebundenen Prinzip.
- Empfohlen als Ausgangspunkt: Option A.
- CORS: `GET`, `HEAD`, `OPTIONS` und `Range` müssen für Manifest und Segmente zulässig sein (heute bereits abgedeckt).
- Telemetrie bleibt `ClientReported`; Bitratenwechsel sind clientseitige Meldungen und keine verifizierte Übertragung.

## Erwogene Alternativen

- Konvertierung im Browser (`ffmpeg.wasm`): Dateien liegen komplett im Arbeitsspeicher; auf Mobilgeräten ungeeignet für große Videos. Höchstens optional für kleine Dateien.
- Azure Media Services: eingestellt, keine Option.
- Fertige Videodienste oder Azure-Transcode-Dienste: neue Ressourcen, Kosten und Datenabfluss; nur nach Freigabe.
- Mehrere fertige MP4-Stufen mit manueller Qualitätswahl: weniger Aufwand als HLS, aber kein automatisches Umschalten. Sinnvoller Zwischenschritt.
- CDN mit Token-Auth (Front Door/CDN): bessere globale Auslieferung, neue Ressource. Nicht Teil dieses Vorschlags.
- Nur Codec-Prüfung, keine Konvertierung: kleinste Variante, ausreichend, falls Nutzer selbst H.264 liefern.

## Auswirkungen

- Datenmodell: Codec-/Qualitäts-/Statusfelder an `VideoVersion`; optional Variantenliste. Bestehende Videos bleiben unverändert und gelten als „nicht geprüft“, bis sie nachträglich analysiert werden.
- Speicher/Kontingent: Mehrere Stufen belegen Hypothese: grob das Doppelte bis Dreifache der Quelle. Kontingentregeln müssen festlegen, ob abgeleitete Versionen zählen.
- Löschen: Löschen eines Videos entfernt auch abgeleitete Blobs. Upload-Cleanup berührt finale und abgeleitete Blobs weiterhin nie.
- UI: Formatfehler, Konvertierungsstatus (`ClientReported` vs. serverseitig), Anzeige der verfügbaren Qualitäten.
- Recorder: bevorzugt bereits H.264/AAC-MP4 (`MediaRecorder`), wenn der Browser es anbietet.

## Sicherheit

- Medienparser und ffmpeg sind Angriffsfläche: Sandbox/Container ohne Privilegien, Ressourcen- und Zeitlimits, aktuelle Versionen, keine Verarbeitung im Webprozess.
- Keine SAS-URLs oder Storage-Keys in Logs oder Dateien; Worker-Logs ohne URLs.
- Eingabe-SAS: eine Blob, nur Read, kurz gültig. Ausgabe: nur Create/Write auf den festgelegten Zielpfad.
- Fehlerhafte oder bösartige Dateien werden nie freigegeben.

## Nicht in diesem ADR

- Keine Umsetzung, keine neuen Azure-Ressourcen, kein Deployment, keine Datenmigration, keine Produktionslasttests, kein Container-/Volume-Wechsel.
- Lizenzprüfung für H.264/AAC/HEVC ist vor breiter Veröffentlichung eigenständig zu klären.

## Offene Fragen

1. Sind H.264/AAC verbindlich oder soll HEVC (iPhone) ohne Konvertierung durchgelassen werden?
2. Wo läuft der Worker (lokal per Docker, eigener Azure-Dienst)? Das bestimmt Kosten und Freigaben.
3. Zählen abgeleitete Versionen zum Benutzerkontingent?
4. HLS-Zugriff: Option A (Portal-signiertes Manifest) oder B (Verzeichnis-SAS, hierarchischer Namespace)?
5. Welche Qualitätsstufen und Maximalauflösung/-bitrate?
6. Sollen Bestandsvideos nachträglich analysiert oder konvertiert werden?

## Akzeptanzkriterien

Stufe 1:
- Nicht unterstützter Codec wird vor Freigabe mit klarer Meldung abgewiesen; unterstützte H.264/AAC-Datei wird akzeptiert.
- Parser hat Größen-, Tiefen- und Zeitlimit; Tests ausschließlich mit synthetischen Dateien (H.264/AAC, HEVC, defekt, `moov` am Ende).
- Kein Gesamtdownload der Datei im Portal.

Stufe 2:
- MOV/HEVC-Testdatei wird zu H.264/AAC-MP4 konvertiert; Quelle bleibt unverändert.
- Fehlgeschlagene Konvertierung gibt nichts frei, Status ist sichtbar, Retry ist idempotent.
- Worker-Limits sind belegt (Testfall mit Zeit-/Speicherüberschreitung).

Stufe 3:
- Wiedergabe mit gedrosselter Bandbreite wechselt die Stufe; gemessen mit neuem Capture, bevor Verbesserungen behauptet werden.
- Alle Segment-URLs sind blobgebunden, nur lesend und kurz gültig (Option A); Erneuerung unterbricht die Wiedergabe nicht.
- Fallback auf progressives MP4 funktioniert; Telemetrie bleibt `ClientReported`.

# ADR-019: Codec-Prüfung, Konvertierung und adaptives Streaming

- Status: Stufe 3 umgesetzt (Freigabe 2026-12-14, Azurite und Azure-Speicher; Konverter läuft lokal in Docker und nutzt die Portal-Identität mit nur lesend eingebundenem Datenverzeichnis); Stufe 1, Stufe 2 und ein Konverter in der Cloud offen
- Abweichungen der lokalen Umsetzung: Containername aus dem Blobnamen abgeleitet (kein Datenmodell-Feld); Warteschlange ist der regelmäßige Abgleich mit dem finalen Container; SAS-Laufzeit 1,5 × Videolänge + 15 min (max. 6 h, nie über Freigabeende) ohne Erneuerung; ohne Media Source bleibt die MP4. Bestehende lokale Videos werden nur gelesen und zusätzlich konvertiert.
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
- Zugriffsschutz (Entscheidung des Auftraggebers, 2026-12-14): **ein privater Container pro Film** für alle HLS-Dateien (Manifeste und Segmente), Leserecht über eine **Container-SAS** (`sr=c`, nur `r`, kein `l`/`w`/`d`).
  - Container: `hls-<zufällige-id>` (Kleinbuchstaben/Ziffern, ≤ 63 Zeichen), angelegt vom Worker beim ersten Konvertieren in demselben Storage-Konto. Die bestehenden Container `video-temp` und `videos-private` und ihre Defaults bleiben unverändert; Bestandsvideos werden nicht migriert.
  - SAS-Lebensdauer: kurz, aber mindestens Videolänge plus Reserve, höchstens bis Freigabeende. Im Entra-Modus ist es eine User-Delegation-SAS.
  - **Manifest über das Portal:** Relative Segment-URLs übernehmen die SAS-Query nicht (Safari-nativ lädt Segmente ohne Token). Deshalb liefert das Portal Master- und Variantenmanifest als kleine Textantworten (`/hls/{shareId}/…`, ohne Videodaten, `no-store`) und schreibt absolute Segment-URLs mit der Container-SAS ein. Segmente kommen weiterhin direkt vom Blob Storage.
  - **Erneuerung:** `hls.js` kann das Token pro Request austauschen (Erneuerung ohne Unterbrechung). Safari-nativ kann das nicht; dort muss die SAS-Laufzeit die Wiedergabe abdecken. Das ist ein Kompromiss, der in den Tests belegt werden muss.
  - **Widerruf:** Eine bereits ausgestellte SAS lässt sich nicht einzeln widerrufen. Mit Container pro Film bleibt als Notbremse das Löschen des Containers oder, bei Konto-Schlüssel-SAS, eine Stored Access Policy. User-Delegation-SAS (Entra) unterstützt keine Stored Access Policy; dort widerruft nur der Delegationsschlüssel (betrifft alle SAS) oder das Löschen des Containers.
  - **Vorteile:** Rechte sind pro Film isoliert, ein Film ist mit einer Operation löschbar, wenige URLs und ein einfacher Player. **Nachteile:** Container-SAS ist breiter als Blob-SAS (alle Dateien des Films lesbar), viele Container im Konto, Anlegen/Löschen braucht Container-Rechte für die Worker-Identität (nicht für das Webportal), und die Regel „Containerumbenennung/Migration nur mit Freigabe“ aus `AGENTS.md` bleibt bestehen.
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
- Eingabe-SAS: eine Blob, nur Read, kurz gültig. Ausgabe: Worker-Identität darf nur Container mit Präfix `hls-` anlegen/beschreiben; Webportal bekommt nur Lesezugriff zum SAS-Ausstellen.
- KI-Analyse von Videoinhalten ist hier nicht spezifiziert (siehe offene Fragen).
- Fehlerhafte oder bösartige Dateien werden nie freigegeben.

## Nicht in diesem ADR

- Keine Umsetzung, keine neuen Azure-Ressourcen, kein Deployment, keine Datenmigration, keine Produktionslasttests, kein Container-/Volume-Wechsel.
- Lizenzprüfung für H.264/AAC/HEVC ist vor breiter Veröffentlichung eigenständig zu klären.

## Offene Fragen

1. Sind H.264/AAC verbindlich oder soll HEVC (iPhone) ohne Konvertierung durchgelassen werden?
2. Wo läuft der Worker (lokal per Docker, eigener Azure-Dienst)? Das bestimmt Kosten und Freigaben.
3. Zählen abgeleitete Versionen zum Benutzerkontingent?
4. (Entschieden: Container pro Film mit Container-SAS und Portal-Manifest.) Offen: SAS-Laufzeit für Safari-nativ, Namensschema und Aufbewahrung der Container nach Löschen eines Films.
5. Welche Qualitätsstufen und Maximalauflösung/-bitrate?
6. Sollen Bestandsvideos nachträglich analysiert oder konvertiert werden?
7. KI-Analyse des Films (Anforderung vom 2026-12-14, Satz unvollständig): Was genau soll bestimmt werden (z. B. Szenen/Kapitel, Transkript, Titel/Inhalt erkennen)? Und darf sie nur lokal laufen? Private Videos an externe KI-Dienste zu senden ist ein Datenschutz- und Freigabethema.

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
- Die Container-SAS ist nur lesend (`r`), auf genau den Film-Container beschränkt und läuft vor Freigabeende ab; Erneuerung mit `hls.js` unterbricht die Wiedergabe nicht; Safari-nativ ist gesondert getestet.
- Löschen eines Films entfernt seinen HLS-Container; ein Zugriff mit abgelaufener oder fremder SAS wird abgelehnt (synthetischer Test).
- Fallback auf progressives MP4 funktioniert; Telemetrie bleibt `ClientReported`.

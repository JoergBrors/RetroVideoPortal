# ADR-010 — Unterstützte Videoformate und Codecs

**Status:** Proposed · Freigabe ausstehend
**Datum:** 2026-12-11
**Fortführung:** [ADR-019](../../docs/ADR/ADR-019-konvertierung-und-adaptives-streaming.md) (Entwurf zu Codec-Prüfung, Konvertierung, adaptivem Streaming)

## Kontext

0.1 akzeptiert laut bestehender Anforderung fertige MP4-Dateien. MP4 ist ein Container und legt nicht allein Video-/Audiocodec fest. Smartphoneaufnahmen können MOV/QuickTime oder MP4 mit H.264/AAC oder HEVC/H.265 erzeugen. Wiedergabe hängt von Container, Codec, Profil, Browser, Betriebssystem und Hardware ab.

## Entscheidungsvorschlag

0.1 akzeptiert ausschließlich MP4-Container und führt keine Konvertierung durch. Empfohlenes interoperables Profil: H.264/AVC Video mit AAC Audio. H.265/HEVC wird erst nach realer Geräte-/Lizenz-/Browsermatrix freigegeben; MP4-Dateiendung allein genügt nicht. MOV wird zunächst abgelehnt. Formatprüfung erfolgt serverseitig anhand tatsächlicher Container-/Streamdaten.

## Betrachtete Alternativen

- Nur Endung `.mp4` prüfen: unzureichend, leicht manipulierbar und kein Codecbeleg.
- MP4 mit enger H.264/AAC-Validierung: gewählt als Basis, sofern das Profil Nutzeranforderungen erfüllt.
- MOV/H.265 direkt akzeptieren: größere Interoperabilitäts-/Lizenzunsicherheit.
- Automatisch transkodieren: nicht 0.1, erheblicher Betriebs- und Kostenaufwand.

## Vorteile

Klare Minimalanforderung, breite erwartete Wiedergabekompatibilität mit H.264/AAC, keine Konvertierungsinfrastruktur im MVP.

## Nachteile

Einige iPhone-/Android-Aufnahmen nutzen HEVC; diese können trotz MP4-Hülle abgelehnt werden oder nicht überall laufen. Codecvalidierung benötigt serverseitige Medienanalyse.

## Sicherheitsaspekte

Containerparser ist Angriffsfläche; mit begrenzten Ressourcen/Timeouts und aktualisiertem Werkzeug prüfen. Datei-MIME und Erweiterung sind nicht vertrauenswürdig. Keine Verarbeitung in privilegiertem Kontext; fehlerhafte Medien nicht freigeben.

## Technische Einschränkungen

Codecunterstützung hängt vom OS/Browser/Hardware-Decoder ab. Ein H.264-Profil muss konkrete Profile/Level/Audio-Sampleraten festlegen. Patent-/Lizenzfragen vor breiter Veröffentlichung prüfen.

## Auswirkungen auf andere Komponenten

Uploader-Validierung, Formatfehlermeldungen, Empfänger-Player, Abnahmematrix aus iPhone/Android/Desktop, mögliche spätere Codecmetadaten in VideoVersion.

## Offene Fragen

Ist H.264/AAC verpflichtend oder soll HEVC in 0.1 eingehen? Welche Profile/Level? Darf später serverseitig transkodiert werden? Welche Lizenzprüfung ist erforderlich?

## Akzeptanzkriterien

- 0.1-Anforderung MP4 bleibt unverändert; MOV und unbekannte Container werden abgelehnt.
- Serverseitige Prüfung unterscheidet Container und Video-/Audiocodec; Browser-MIME ist kein alleiniger Nachweis.
- Unterstützte Profile sind im UI und in Tests explizit dokumentiert.
- Ungeeignete/defekte Datei wird vor Freigabe abgewiesen; keine automatische Konvertierung.
- Desktop-, Android- und iOS-Playback für freigegebene Profilmatrix wird getestet.

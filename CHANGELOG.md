# Changelog

## 0.2.0 (unveröffentlicht) — KI-Videoanalyse mit mehreren Anbietern

- Optionale Analyse ausgewählter Einzelbilder (Gemini, OpenAI, Azure AI Foundry, xAI Grok, macOS-Agent, Mock), standardmäßig aus.
- Modell, Azure-Ziel und API-Schlüssel auf der Adminseite pflegbar (Schlüssel verschlüsselt, nur Eingabe).
- Batch-Protokoll mit Wiederanlauf, Batch-Monitor (mit „Jetzt senden“) und JSON-Download.
- Schrittweiser Status mit Fortschritt; Bildextraktion vor wartenden Konvertierungen; Videotitel und Links in der Auftragsliste.
- Ausgabe-Tokens standardmäßig 4000, nachdem eine Gemini-Antwort bei 1500 abgeschnitten wurde.
- Leere oder blockierte Anbieterantworten: Grund wird angezeigt; leere Antworten werden begrenzt wiederholt, inhaltliche Blockaden nicht. Ausgabelimit wächst mit der Bildanzahl; feinere Szenengliederung (Prompt 1.2).
- Datenschutzprofile je Video, Budgets mit Reservierung, bearbeitbarer Preiskatalog, Adminseite, CSV/JSON-Export.
- Worker/Tray 1.2.0: neuer Auftragstyp `frames` mit begrenztem Range-Lesen.
- Umstieg und Rückweg: `doc/RELEASE-0.2.0.md`. Von den echten Anbietern ist nur Gemini gelaufen; der Apple-Agent ist nicht getestet.

## Unveröffentlicht — Hilfe und Dokumentation

- Neue bebilderte Schritt-für-Schritt-Hilfe (`doc/hilfe.md`); README und Worker-Anleitung aktualisiert.
- Fehler behoben: Videobibliothek und Freigaben zeigten `v@video.Version` bzw. `v@share.Version` statt der Versionsnummer.
- Veraltete Hinweise auf der Upload- und der Workerseite korrigiert.

## Unveröffentlicht — Agent 1.1.2

- Gleiche Versionsangabe (ohne Commit) für Docker-Worker, Agenten und Downloadliste; der Docker-Worker meldet jetzt die Prüfsumme seiner DLL.
- Fehler behoben: Der Portalbefehl „doctor“ prüfte die Konfiguration eines externen Agents und meldete im Container „/app/.config denied“ und „nicht registriert“. Er prüft jetzt den laufenden Worker.

## Unveröffentlicht — Workerseite schneller beim ersten Aufruf

- Die Prüfsummen der Agent-Dateien werden beim Portalstart im Hintergrund berechnet (gemessen: je Datei rund 0,9 s im Container).
- Bei nicht erreichbaren Workern wird eine alte Versionsangabe als „Stand des letzten Kontakts“ gekennzeichnet.

## Unveröffentlicht — Agent 1.1.1

- Fehler behoben: Dem Tray fehlte das Avalonia-Design, dadurch erschien unter Windows kein Kontextmenü (also auch kein „Beenden“).
- `setup` beendet vor der Installation laufende Worker und Trays des Benutzers.
- Version in der Downloadliste (`version.txt` aus den Veröffentlichungsskripten); alte Agenten sind in der Workerliste markiert.

## Unveröffentlicht — Agent 1.1.0: fensterlos, Version mit SHA, Statistik

- Keine Konsolenfenster mehr: ffmpeg/ffprobe starten versteckt; der Hintergrundbetrieb unter Windows läuft über das fensterlose Programm. Sichtbar bleibt nur die Einrichtung.
- Version (mit Commit) und SHA-256 des Pakets in Tray, `status` und Adminseite, dort mit Vergleich zum Download.
- Tray: Untermenü „Statistik“ (Laufzeit, Aufträge, Arbeitszeit, verarbeitetes Video, Systemwerte, letzte Aufträge).
- Nicht geprüft: Tray-Menü und Fensterverhalten visuell.

## Unveröffentlicht — Kommandozeile im Benutzer-PATH

- `setup` installiert immer beide Programme und macht `rvp-worker` für den Benutzer aufrufbar; `--remove` nimmt den Eintrag zurück.

## Unveröffentlicht — Ein Paket je System

- Das Tray-Programm ist in die Agent-Datei eingebettet und wird von `setup` entpackt; die Veröffentlichung komprimiert die Einzeldatei.

## Unveröffentlicht — Geführte Agent-Installation

- `rvp-worker setup` (auch per Doppelklick): Registrierung, ffmpeg, Tray oder Hintergrund, Autostart, Start; nur im Benutzerkontext, Abbruch bei erhöhten Rechten; `--remove` entfernt Programme und Autostart.
- Geprüft: Autostart-Inhalte und Eingaben per Test. Nicht geprüft: der interaktive Ablauf selbst, macOS, Linux.

## Unveröffentlicht — Tray-Programm, Fernbefehle, mehr Status, QSV

- Neu `rvp-worker-tray` (Avalonia): Infobereich/Menüleiste/Statusleiste mit Status im Kontextmenü; Autostart-Optionen in den Skripten; Benachrichtigungen unter Linux und macOS.
- Adminseite: feste Befehle an Worker mit ausklappbarer Ausgabe, ohne freie Eingabe und ohne Shell.
- Mehr Statusangaben: Prozent, Quellauflösung und -länge, Geschwindigkeit, hochgeladene Segmente; `rvp-worker status` zeigt laufende Aufträge.
- Fehler behoben: Die QSV-Probe scheiterte unter Windows an einem unnötigen `hwupload`; `h264_qsv` wird jetzt erkannt (auf einem Intel Iris Xe geprüft).
- Nicht geprüft: Tray-Menü visuell, macOS und Linux, Autostart-Skripte, Befehle gegen einen laufenden Stack, eine QSV-Konvertierung im Auftrag, QSV unter Linux.

## Unveröffentlicht — Worker löschen, Storage-Adresse in der Oberfläche

- Widerrufene externe Worker lassen sich endgültig löschen. Der Docker-Worker nicht: er würde sich neu registrieren und den Widerruf aufheben.
- Die Storage-Adresse für externe Worker ist unter „Allgemein“ einstellbar (Vorrang vor `WORKERS_TRANSFER_ENDPOINT`, wirkt ohne Neustart; nie localhost, ohne Pfad/Zugangsdaten). Die Port-Bindung von Azurite bleibt Sache von Docker Compose.
- Geprüft mit synthetischen Tests; die Seite nicht im Browser.

## Unveröffentlicht — ffmpeg-Download im Agent

- `rvp-worker tools install` lädt ffmpeg/ffprobe (BtbN-Build) mit SHA-256-Prüfung in das Worker-Verzeichnis; der Worker findet sie dort automatisch. Windows x64 und Linux x64/ARM64; kein Eingriff in das System.
- Nicht getestet: der Download selbst (der Testlauf wurde nicht freigegeben); gebaut und kompiliert.

## Unveröffentlicht — Agent-Download und Betriebswerte

- Adminseite „Worker“: Agent-Dateien je Plattform herunterladen (Größe, SHA-256, nur bekannte Plattformkennungen), fertiger `register`-Befehl nach dem Anlegen.
- Heartbeat meldet CPU, RAM, freien Platz, Cache, Aufträge und Laufzeit; das Portal begrenzt die Werte auf plausible Bereiche und zeigt Nichtmessbares als „n/v“.
- Fehlt ffmpeg, bricht der Agent nicht mehr mit Stacktrace ab, sondern meldet das Problem ans Portal und nimmt keine Aufträge an.
- Compose: `./artifacts/worker` wird nur lesend nach `/agents` im Portal eingebunden.
- Getestet: Windows-Agent (x64, nativ auf diesem Rechner) gegen einen Wegwerf-Stack: Registrierung, Heartbeat mit echten Messwerten, Problemmeldung bei fehlendem ffmpeg, Abmelden. Nicht getestet: die Download-Schaltfläche im Browser (Admin-Anmeldung braucht ein interaktives Terminal), Auftragsbearbeitung auf Windows (kein ffmpeg installiert; es wurde nichts installiert).

## Unveröffentlicht — Verteilter Transcoder, Paket P8 (Abschluss)

- Neu: `doc/worker.md` (Installation, Voraussetzungen, Register/Run/Benchmark, Skripte, Schlüsselspeicher, bekannte Grenzen), Abschnitte P6–P8 in der Architekturdoku, ADR-020 bis ADR-028, README-Verweise.
- Keine Veröffentlichung, kein Azure-Deployment, kein Zusammenführen nach `main`.

## Unveröffentlicht — Verteilter Transcoder, Paket P7 (Statusanzeige und Empfehlungen)

- Der Worker meldet zusätzlich Phase (Downloading, Analyzing, CreatingPlayableMp4, EncodingHls, UploadingSegments, Validating) und einen kurzen Detailtext (Encoder, hochgeladene Segmente). Der Server entfernt Steuerzeichen und kürzt auf 40/200 Zeichen.
- Die Videobibliothek zeigt für laufende Aufträge Statusname, Worker, Detail, Laufzeit, Versuch und eine als „geschätzt“ gekennzeichnete Restzeit. Die Restzeit entsteht nur bei laufender Kodierung aus dem gemessenen Verhältnis von Fortschritt zu Laufzeit (ab 5 % und 10 s).
- „Bereit“ und der Abschluss der Fortschrittsanzeige kommen weiterhin ausschließlich aus dem veröffentlichten Dateistatus; Auftragsdaten ergänzen ihn nur.
- Adminseite: Abschnitt „Empfehlungen“ aus Benchmarks und Laufzeiten abgeschlossener Aufträge. Ohne Messwerte gibt es keine Empfehlung; nichts wird automatisch geändert.
- Nicht in Docker geprüft: die neue Anzeige gegen einen laufenden Stack; Tests mit synthetischen Daten (156 Tests grün).

## Unveröffentlicht — Verteilter Transcoder, Paket P6 (externe Worker)

- `rvp-worker` als Kommandozeile: `register`, `run`, `status`, `doctor`, `benchmark`, `unregister`, `version`. Registrierung nur über HTTPS (Klartext nur mit `--allow-insecure-localhost` für localhost); der Code ist einmalig, der Schlüssel liegt im Schlüsselspeicher des Systems (Windows DPAPI, macOS-Schlüsselbund, Linux Secret Service, sonst Datei mit Modus 0600) und nie in der Konfigurationsdatei oder im Protokoll.
- Eigenständige Builds (self-contained, eine Datei) für linux-x64/arm64, osx-arm64/x64, win-x64/arm64 mit `scripts/worker/publish.ps1|sh`; Skripte zum Installieren, Aktualisieren, Starten, Stoppen, Entfernen und Messen unter `scripts/worker/{windows,macos,linux}` (Benutzerdienste ohne Administratorrechte).
- FFmpeg/FFprobe-Pfade einstellbar (`--ffmpeg`, `--ffprobe`, `FFMPEG_PATH`, `FFPROBE_PATH`).
- Scheduling-Strategien: Ausgewogen, Hardware zuerst, Schnellster zuerst (nach gemessenem Benchmark), Nur lokal, Nur extern, Manuell; Aufträge lassen sich einem Worker zuweisen.
- Externe Worker bei lokalem Storage nutzen `Workers:TransferEndpoint` (nie localhost oder docker-interne Namen); ohne ihn erhalten sie keine Aufträge. Bei Azure-Storage gelten die jobbezogenen SAS wie beim lokalen Worker.
- Neue Worker-API: `POST /benchmark`, `POST /unregister`.

## Unveröffentlicht — Verteilter Transcoder, Paket P5 (Adminoberfläche)

- Neue Seite „Videokonvertierung“ (nur Administratoren) mit den Bereichen Allgemein, Performance-Profile, Qualitätsstufen, Hardware, Worker, Job-Warteschlange, Temp-Speicher, Monitoring und Diagnose.
- Einstellungen liegen in `transcode-settings.json` im Datenverzeichnis und gelten ohne Neustart: Betriebsart (Lokal/Hybrid/Nur extern), Anhalten der Warteschlange, Profile Fast/Balanced/Quality/Legacy/Custom, eigene Stufen mit Bitraten, Encoder, Zeitlimit, Uploads, Cache, Mindestplatz, Heartbeat und Abfrageintervall. Standard bleibt das bisherige Profil „Legacy“.
- Jeder Auftrag trägt eine Momentaufnahme des Profils und die Einstellungsversion; spätere Änderungen wirken nur auf neue Aufträge.
- Worker lesen die globalen Werte über `/configuration`; Grenzen aus ihrer Umgebung haben Vorrang.
- Worker: Registrierungscode erzeugen (einmalig sichtbar), aktivieren/deaktivieren, auslaufen lassen, widerrufen.
- Warteschlange: abbrechen, erneut versuchen, neu konvertieren (neuer Auftrag mit eigener Ausgabe-Generation).
- Monitoring und Diagnose zeigen nur gemessene Werte und konkrete Hinweise; es gibt keine freien FFmpeg- oder Shell-Eingaben.

## Unveröffentlicht — Verteilter Transcoder, Paket P4 (Kodierung)

- Alle Qualitätsstufen entstehen in einem FFmpeg-Prozess (Quelle einmal dekodiert, `split`/`scale`, `var_stream_map`, Master-Playlist von FFmpeg). Fällt das aus, folgt automatisch Stufe für Stufe, bei Hardware-Encodern zuletzt die CPU. Umschaltbar mit `WORKER_HLS_MODE=sequential`.
- Hardware-Encoder (NVENC, VideoToolbox, QSV, VAAPI, AMF) werden beim Start mit einem echten Probelauf geprüft; nur bestandene werden genutzt, sonst `libx264`. Auswahl mit `WORKER_ENCODER` (`auto` oder ein bekannter Name; freie Eingaben werden nicht an FFmpeg weitergegeben).
- Keine Hochskalierung; Hochformat und Quellen ohne Ton werden richtig behandelt.
- Fertige Segmente werden schon während der Kodierung hochgeladen. Die Ablage bleibt unverändert (`master.m3u8`, `rXXX/index.m3u8`, `init.mp4`, `segNNNNN.m4s`).

## Unveröffentlicht — Verteilter Transcoder, Paket P3 (Grundlagen für Tempo)

- Je Quellversion ein Download: Der Worker hält Quelldateien in einem Cache (Alters- und Größengrenze, nie in Benutzung befindliche Dateien entfernt); die zweite Stufe eines WMV-Films lädt nichts erneut.
- Ein einziger ffprobe-Aufruf mit JSON-Ausgabe; Titelbilder zählen nicht als Videospur; Quellen ohne Ton erhalten keine Audio-Bandbreite in der Master-Playlist.
- Fertige Stufen werden schon während der nächsten Kodierung hochgeladen (bis zu vier gleichzeitig, `WORKER_UPLOAD_PARALLELISM`); die Master-Playlist kommt zuletzt.
- Ein fehlgeschlagenes Vorschaubild verhindert die abspielbare MP4 nicht mehr.
- Neue Einstellungen: `WORKER_NAME`, `WORKER_MAX_JOBS`, `WORKER_CACHE_SIZE_GB`, `WORKER_MIN_FREE_DISK_GB`. Bei zu wenig freiem Platz übernimmt der Worker keine neuen Aufträge.
- Das Fortschrittsmelden ist von FFmpeg entkoppelt (eigene Schleife alle 5 s, verlängert die Lease).

## Unveröffentlicht — Verteilter Transcoder, Paket P2 (Docker-Worker über die API)

- Der Docker-Konverter holt Aufträge über die Portal-API, registriert sich selbst und braucht weder Portalvolume noch Storage-Schlüssel.
- Zugriff nur je Auftrag: Quelle lesen, neuen Ausgabecontainer beschreiben. Das Portal prüft die Ausgabe und schaltet sie erst dann frei.
- WMV: die schnelle MP4 ist ein eigener Auftrag und wartet nicht hinter langen Konvertierungen.
- `HLS_INTERVAL_SECONDS` gilt nur noch für den bisherigen Konverter (`docker-compose.legacy-transcoder.yml`).

## Unveröffentlicht — Wiedergabe bei langsamer Leitung

- Playlist der laufenden Stufe unter dem Player abrufbar.
- Anzeige von Stufe, Puffer und geschätzter Leitung; bei langsamer Verbindung werden nach einem Hänger erst 40 s gepuffert.
- Zusätzliche 240p-Stufe, größerer Vorlaufpuffer und vorsichtiger Start des Players. Noch nicht mit neuem Capture gemessen.

## Unveröffentlicht — Verteilter Transcoder, Paket P1 (Grundlage, noch nicht aktiv)

- Jobmodell mit Leases, Fencing Token und begrenzten Wiederholungen; Worker-Registrierung mit Einmalcode; Worker-API v1 (nur mit `Workers:ApiEnabled=true`). Der bisherige Konverter arbeitet unverändert weiter.
- Ergänzt: `start`, `renew`, `instructions`, `configuration`, `capabilities`, Betriebsarten `Local`/`Hybrid`/`RemoteOnly`, Jobanlage nach abgeschlossenem Upload.

## Unveröffentlicht — Uploadfehler bei gemischter Speicherkonfiguration

- Azure-Endpunkt bei lokal signierter SAS wird mit verständlicher Meldung abgelehnt, statt unbrauchbare Upload-Links auszugeben.
- Beim Wechsel zwischen Azure und lokalem Storage wechselt der öffentliche Blob-Endpunkt mit; die Videobibliothek zeigt den Speicherort.
- Der gewählte Speichermodus gilt beim Start für Endpunkt und HTTPS-Pflicht, auch wenn die Admin-Datei noch Werte des anderen Modus enthält.
- Suche nach hängenden Upload-Prüfungen läuft auch auf Azure Table Storage (kein Filter auf null).
- Videobibliothek zeigt den Konvertierungsstand mit Fortschrittsbalken und aktualisiert ihn selbst.
- WMV-Upload: der Konverter erzeugt zuerst eine schnelle MP4 samt Vorschaubild, danach die HLS-Stufen; der Download liefert das Original.
- Adaptives Streaming (HLS) für den lokalen und den Azure-Storage (User-Delegation-SAS): Konverter-Container mit FFmpeg, ein privater Container je Film, Player mit hls.js und MP4-Fallback.
- Beim Auswählen des Azure-Storage im Adminbereich setzt das Portal die Blob-CORS-Regel selbst; fremde Regeln bleiben erhalten.
- Nach dem ersten endgültigen Blockfehler stoppt der Browser alle Uploads; vorher wurden alle restlichen Blöcke weiter gesendet.

## Unveröffentlicht — Bildbeschreibung per OpenAI Batch API

- Videos lassen sich beim Upload für eine gebündelte Beschreibung einreihen (halber Preis, bis 24 h). Ergebnis in der Videobibliothek, Übernahme erst nach Klick. Keine automatische Wiederholung bei unklarer Einreichung.

## Unveröffentlicht — OpenAI als Anbieter für die Bildbeschreibung

- Neuer Anbieter `OpenAI` (`gpt-5.6-luna`, `detail: low`, `store: false`), standardmäßig weiterhin aus. Standbilder verlassen dabei das System; Zustimmung je Aufruf in Oberfläche und API.
- Kostengrenze je Bild (0,002 EUR) wird beim Start geprüft; Verbrauch wird geloggt. Schlüssel nur aus Umgebung/Secret.

## Unveröffentlicht — KI-Beschreibung von Standbildern (lokal, standardmäßig aus)

- Neue API `POST /api/describe` und `GET /api/describe/status`: beschreibt wenige Standbilder über einen lokalen Ollama-kompatiblen Bildmodell-Server und liefert einen unverifizierten Titel-/Beschreibungsvorschlag. Zielhosts sind per Allowlist auf lokale Hosts beschränkt (keine externen KI-Dienste); eigene Rate-Limit-Policy `ai-describe`; höchstens eine Beschreibung gleichzeitig.
- Upload-Seite: Button „Beschreibung vorschlagen“ (nur wenn aktiviert); Vorschlag wird erst nach Klick übernommen. Details: `docs/AI_DESCRIPTION.md`.

## Unveröffentlicht — Vorschaubild und Bildentnahme

- Browser entnimmt beim Auswählen bzw. Aufnehmen bis zu 6 verkleinerte Standbilder und zeigt Dauer/Auflösung; ein kontrastreicher Frame wird als Vorschaubild markiert. Lokal, ohne Übertragung; nicht dekodierbare Dateien erhalten eine Meldung, der Upload bleibt möglich.
- Nach erfolgreichem Upload wird das Vorschaubild optional gespeichert (`POST/GET /api/videos/{id}/thumbnail`, JPEG ≤ 256 KiB, nur Besitzer) und in der Videobibliothek angezeigt; Löschen eines Videos löscht auch das Vorschaubild. Keine Schemaänderung, keine Migration.
- Gemeinsamer Uploader-Filter (Rolle, CSRF) jetzt für `/api/uploads` und `/api/videos`.

## Unveröffentlicht — Videorecorder und gemeinsame API

- Neuer Browser-Videorecorder (Kamera/Mikrofon oder Bildschirm, Pause, lokales Speichern) auf der Upload-Seite; nimmt nur MP4 auf und übergibt die Datei an den bestehenden SAS-Blockupload. Details: `docs/CLIENT_API.md`.
- Gemeinsames Client-Modul `window.RVP` (`rvp-common.js`): Retry-After/Backoff/Portal-Client aus `upload.js` ausgelagert, Verhalten unverändert.
- Upload-Endpunkte in der Routengruppe `/api/uploads` mit gemeinsamem Filter für Rolle und CSRF zusammengefasst; Rate-Limit-Policies bleiben getrennt.

## Unveröffentlicht — Korrekturen Upload und Download (Review)

- Testprojekt an die asynchrone SAS-API angepasst; der CI-Build war seit `8ae1562` wegen nicht mehr existierender `CreateWriteSas`/`CreateReadSas`/`CreateDownloadSas`-Aufrufe rot.
- SAS-Erneuerung scheiterte mit HTTP 400, wenn gleichzeitig eine Fortschrittsmeldung dieselbe Sitzungszeile aktualisierte; der Upload brach dann ab. Jetzt kurzer optimistischer Retry, gespeicherter SAS-Ablauf wird nie verkürzt.
- Automatische Bereinigung vor jedem neuen Upload löschte Stagingblobs ohne Retention und auch von FAILED-Sitzungen, die als fortsetzbar angezeigt werden. Sie markiert jetzt nur abgelaufene Sitzungen; Blobs löscht ausschließlich der Cleanup-Dienst (letzte SAS + Retention).
- `/complete` kennzeichnet echte MP4-/Größenprüffehler mit `code = VALIDATION_FAILED`. Der Browser verwirft die Sitzung nur noch dann, nicht mehr bei Parallel-/Statuskonflikten.
- Blockgröße wird pro Upload-Sitzung im Browser festgehalten, damit eine geänderte Admin-Blockgröße bestätigte Blöcke beim Fortsetzen nicht falschen Byte-Bereichen zuordnet.
- Abgelaufene Upload-SAS wird pro Block einmal erneuert, auch wenn der 403 nicht beim ersten Versuch auftritt.
- Download-SAS signiert `Content-Disposition` mit dem ursprünglichen Dateinamen (RFC 5987) statt des internen Blobnamens.
- Streaming-Link wird nach Wiedergabeende weiter erneuert; vorher beendete die SAS-Erneuerung den Player nach ENDED.
- `pagehide` sendet keinen serverseitig unzulässigen Status `Interrupted` mehr.
- Entra-Modus: Beim Start wird die Blob-CORS-Konfiguration nur gelesen und geprüft (Origin, Methoden, Header). Fehlende Regel oder fehlende Leserechte erscheinen als Warnung `Storage.CorsMisconfigured`/`Storage.CorsUnverifiable`; der Start wird nie blockiert, es wird nichts geschrieben.
- CORS-Origin auf `scheme://host:port` normalisiert; fremde CORS-Regeln bleiben erhalten; Basis-Security-Header ergänzt.
- Mindestlebensdauer für Playback-/Download-SAS auf 2 Minuten angehoben; mit 1 Minute wurde jede SAS als abgelaufen abgelehnt.

## Unveröffentlicht — sichere SAS-Uploads und unveränderliche Videoversionen

- Upload-SAS ist blobgebunden auf serverseitigen Stagingpfad begrenzt; Lebensdauer 30 Minuten, Verlängerung höchstens 120 Minuten ab Sitzungsstart.
- HTTPS-Signaturprotokoll für Produktivbetrieb, getrennte Read-only-Streaming- und Download-SAS, Download-Disposition und keine SAS-URLs in Anwendung-/Blob-SDK-Logs.
- Uploadsession um SAS-Ablauf, Transfer-/Prüfzeiten, Quell-/Ziel-ETag, Istgröße, VideoVersions-ID, FailureReasonCode, CopyOperationId und finalen Pfad erweitert.
- FINALIZING persistiert; Storagekopie bleibt direkt innerhalb Storage mit Quell-IfMatch und Ziel-IfNoneMatch. Serverseitige Videoübertragung bleibt aus.
- Temporäre Daten nach Ablauf letzter SAS und Retention bereinigen; wiederkehrender, begrenzter Sweep erfasst auch alte Stagingblobs ohne Tabellenzeile. Finale Videos werden nie bereinigt.
- SAS-Scope-Unit-Tests und Entity-Roundtrip ergänzt; keine Docker-/Azurite-/1-GiB-Messung, da lokale Docker Engine nicht erreichbar war.
- Bestandscontainerdefaults und Volumes nicht geändert. Containerwechsel erfordert separate Migration.

## Unveröffentlicht — HTTP 429 und Uploadstatus

- 30-Request-Gemeinschaftslimit für Uploadstart, Fortschritt, Status, Finalisierung und Abbruch durch konfigurierbare Endpunkt-Policies mit globalem Schutz ersetzt.
- Uploadinitialisierung und SAS-Ausstellung getrennt; authentifizierte Limits partitionieren nach Identity-Benutzer-ID, Login-/OTP- und andere anonyme Policies nach Client-IP.
- Browserfortschritt auf 3-Sekunden-Aggregation, höchstens eine laufende Meldung pro Upload und sofortige lokale GUI-Aktualisierung umgestellt.
- Starres Status-`setInterval` beseitigt; sequenzielles adaptives Polling pausiert in Hintergrundtabs und stoppt auf Endstatus.
- `Retry-After`, HTTP-Datum, begrenztes exponentielles Backoff und Jitter ergänzt; Finalisierung bleibt idempotent und ein Portal-429 startet keinen Datei-Upload neu.
- Persistente Verifizierungsstartzeit und Wiederaufnahme abgelaufener ETag-Claims ergänzt; Statusabfragen greifen nicht auf Blob Storage zu.
- Rate-Limit- und Uploadverifizierungslogs strukturiert erweitert; Policy- und Betriebsdokumentation sowie Tests aktualisiert.
- Historische 429-Herkunft nicht abschließend bestätigt; gemeinsame ASP.NET-Policy passt zum beobachteten Anfragevolumen, aber Originalantwortheader fehlen. Kein neuer 1-GiB-/PCAP-Referenzlauf.

## Unveröffentlicht — Netzwerk- und Performance-Optimierung

- PcapToLLM erhält priorisierte HTTP-/Durchsatz-/TCP-Fensteraggregate, richtungsgebundene Dienstanalyse, Azure-Blob-Klassifikation, Profile und Mehrmitschnittvergleich.
- Uploadkonfiguration liefert Parallelität, Blockgröße, Retry/Timeout und Statusintervall an den Browser; Fortschritt ist gedrosselt und ausdrücklich clientgemeldet.
- Uploadabschluss prüft Storage-Eigenschaften und MP4-Brand und ist anhand Upload-ID idempotent.
- Lokale, loopbackbeschränkte REST-Benchmarkskripte und Mess-/SAS-Grenzen dokumentiert.
- Keine Docker-Lastmessung mangels erreichbarer Docker Engine; keine produktiven Cloudtests.

## Unveröffentlicht — Direkter Upload-/Playback-Monitor

- Upload-Sitzungen in Azure Table Storage mit ETag-Updates, Statusabfrage und Bereinigung; Browser-Retry/Backoff und SAS-Erneuerung.
- Finalisierung per begrenztem serverseitigem Blocktransfer mit Source-ETag-Bedingung statt vollständigem Video-Download durch Portal.
- Direkter HTML5- und externer Streaming-Link per Read-SAS, Heartbeat und konfigurierte SAS-Erneuerung; Download-Bytes bleiben ausdrücklich unbekannt.
- Playback-Sitzungen, zusammengeführte Zeitbereiche, Messquellen und Freigabeübersicht ergänzt; Retention für Sitzungsdaten konfigurierbar.
- Dokumentiert: SAS-Restlaufzeit nach Widerruf, keine SHA-256-Berechnung, Azure Managed Identity und Storage Diagnostics noch offen.
- Azurite auf 3.38.0 aktualisiert, damit serverseitiges blockweises Kopieren großer Videos lokal unterstützt wird.

## 0.1.0 — 2026-12-11

- Start der freigegebenen Umsetzung als ASP.NET Core 10 LTS Razor-Anwendung mit Identity, Rollen, SQLite und persistenter Data Protection.
- Landingpage-Anmeldung, Admin-Benutzerpflege, temporäre Kennwörter und erzwungener Passwortwechsel.
- Fortsetzbarer direkter Blockupload in privaten Blob-Storage; serverseitige MP4-Brand-/Größenprüfung, SHA-256 und Versionen.
- Persönliche Videofreigaben mit Mailpit, OTP, Ablauf, Widerruf, optionaler Einmalfreigabe und expliziter Kenntnisnahme.
- Integrierter HTML5-Player und kurzlebige Streaming-URL für externe Player mit Range-Unterstützung und Widerrufsprüfung.
- Docker Compose für Portal, Azurite und Mailpit; persistente Volumes, Healthcheck und interaktives Administrator-Erstsetup.
- Unit-Tests für erlaubte MP4-Brands, MOV/QuickTime-Ablehnung und ISO-BMFF-Boxfehler; Dokumentation aktualisiert.
- Kennwortrichtlinie auf mindestens sechs Zeichen ohne Pflicht-Zeichenklassen gesetzt; Erstadmin-Prompt und erzwungener Kennwortwechsel zeigen dieselbe Regel.

## 0.0.1 — Klickdummy

- Responsive Desktop-/Mobil-Upload-Demo mit Dateiablage, Dateiauswahl, Kamera-/Galerieoptionen und simuliertem Teilen-Menü.
- Fortschritt, Rate, Restzeit, Pause/Fortsetzen/Abbruch und Fehlerzustände als Klicksimulation.
- Proposed ADR-007 bis ADR-010 sowie Mobil-/Uploadkonzept.

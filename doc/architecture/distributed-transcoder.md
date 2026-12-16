# Verteilter Transcoder: Baseline und Migrationspfad

Stand: 2026-12-14. Grundlage ist der Entwicklungsauftrag (Pakete P0 bis P8), Referenzcommit `ba4ea8b`.

## Ausgangsstand (bestätigt am Code)

- `RetroVideoPortal.Transcoder` gleicht den finalen Container regelmäßig mit den `hls-*`-Containern ab. Keine Jobs, keine Leases; nur eine Instanz ist vorgesehen.
- Er liest `admin-settings.json`, die Azure-Identität und die Data-Protection-Schlüssel aus dem Portalvolume (nur lesend). Das widerspricht dem Ziel und wird in P2 ersetzt.
- WMV wird zweimal heruntergeladen (schnelle MP4, HLS). HLS-Stufen werden nacheinander kodiert und erst danach einzeln hochgeladen.
- Tests: 72 bestanden vor Beginn von P1.

## Leistungs-Baseline

Kein kontrollierter Benchmark: Docker war beim Start von P0 nicht ansprechbar (Arbeitsspeicher fast voll).
Einzelbeobachtung, nicht reproduzierbar gemessen: ein 594-s-Film in 1080p (H.264, 1,07 GB) brauchte mit vier Stufen 5920 s
bei 4 CPUs einschließlich Upload nach Azurite, während auf demselben Rechner weitere Last lief.

## Zielbild und Reihenfolge

1. P1 (umgesetzt, standardmäßig aus): Jobmodell, ETag-Übernahme, Leases, Fencing, Maschinenidentität, Worker-API, Betriebsarten, Job beim Upload-Abschluss. Die API ist über HTTP mit Speicher im Arbeitsspeicher getestet, nicht gegen Table Storage.
2. P2 (umgesetzt, siehe unten): Docker-Worker nutzt die API, Bootstrap-Registrierung, eigenes Volume, kein Portalvolume mehr. Der Storage-Abgleich bleibt als Recovery für Jobs, deren Anlage fehlschlug.
3. P6 ist Voraussetzung für die Trennung in P2: ohne jobbezogene SAS hätte der Worker keinen Storage-Zugriff. Die SAS-Ausgabe (`/jobs/{id}/credentials`) wird daher mit P2 umgesetzt.

## Worker-API v1 (`/api/workers/v1`, nur mit `Workers:ApiEnabled=true`)

`POST register`, `heartbeat`, `capabilities`, `jobs/claim`, `jobs/{id}/start|progress|renew|complete|fail`;
`GET configuration`, `jobs/{id}/instructions?fencingToken=`. `credentials` folgt mit P2.

`Workers:Mode`: `Local` (Standard), `Hybrid`, `RemoteOnly`; wird bei jeder Übernahme neu gelesen, laufende Jobs bleiben bestehen.
Ein Job erhält beim Anlegen das Profil `Legacy` (entspricht dem bisherigen Konverter) als Momentaufnahme.

## P2: Docker-Worker

- Bootstrap: Das Portal legt einen 30 Minuten gültigen Einmalcode im Volume `worker-bootstrap` ab (Worker liest nur). Der Schlüssel liegt im Volume `worker-identity`. Gesperrte oder widerrufene Worker erhalten keinen neuen Code.
- SAS je Auftrag: Blob-SAS lesend auf die Quelle, Container-SAS (Create/Write) auf `hls-<Hash aus Quelle und Generation>`. Gültig für die Auftragsdauer plus 15 Minuten; ein Widerruf wirkt nicht rückwirkend.
- Veröffentlichung: Das Portal prüft Playlists, Init- und Segmentdateien auf Vorhandensein und Größe und schreibt dann `current.txt` bzw. `playable.txt` in den Grundcontainer. Ohne Zeiger gilt die bisherige Ablage.
- Auftragsarten `mp4` (nur WMV) und `hls`; der Worker hat dafür zwei Kanäle.
- Recovery: Das Portal legt alle 30 s fehlende Aufträge an und entfernt Ausgaben gelöschter Videos.

Am 2026-12-14 in einem getrennten Compose-Projekt mit synthetischen Filmen geprüft: Registrierung, WMV zu MP4 und HLS, MP4 zu HLS,
defekte Datei, Löschen, Worker-Neustart. Nicht geprüft: Azure-Storage, Upload und Wiedergabe über die Oberfläche, Abbruch mitten im Auftrag.

Offen aus P2: Ausgaben abgebrochener Versuche bleiben bis zum Löschen des Videos liegen; `WORKER_NAME`, `WORKER_MAX_JOBS` und Cache-Grenzen folgen mit P3.

## P3: Grundlagen für Tempo

Umgesetzt: Quell-Cache (Schlüssel aus Speicherort ohne SAS und ETag), ein ffprobe-Aufruf, parallele Uploads fertiger Stufen,
entkoppelte Fortschrittsmeldung, Platzprüfung vor der Übernahme, Laufzeiten je Auftrag im Worker-Log
(`DownloadSeconds`, `EncodedAtSeconds`, `TotalSeconds`).

Messung, nur Beobachtung: Mit den synthetischen Testfilmen (20 s 720p MP4, 15 s 480p WMV; drei CPUs, lokaler Azurite) lagen
die HLS-Aufträge bei 12 s und 3 s. Der Download war unter einer Sekunde, daher zeigt der Lauf den Gewinn durch den Cache
nur als `Cached True`, nicht in Sekunden. Ein Vorher-Nachher-Vergleich mit echten Filmen steht aus (P7).

Offen: Upload-Rückstau gegenüber der Kodierung wird noch nicht gemeldet; Mehrstufen-Kodierung in einem Prozess folgt in P4.

## P4: Kodierung

Umgesetzt: Einprozess-Mehrstufenkodierung mit Rückfallkette, Encoder-Erkennung per Probelauf, Encoderwahl (`WORKER_ENCODER`),
Segment-Upload während der Kodierung, Umbenennung der von FFmpeg nummerierten Init-Dateien auf `init.mp4`.

Messung (Beobachtung, ein Lauf, drei CPUs, 60 s 1080p synthetisch, fünf Stufen, lokaler Azurite): Einprozess 64 s, Stufe für Stufe 74 s.
Nicht wiederholt und nicht mit echten Filmen; daraus folgt keine Empfehlung.

Geprüft: Querformat mit Ton, Hochformat ohne Ton, sehr kleine Quelle (eine Stufe), WMV, Ausfall von NVENC/QSV/VAAPI im Container mit Rückfall auf `libx264`.

Nicht umgesetzt oder nicht geprüft:
- Hardware-Encoder auf echter Hardware (NVENC, VideoToolbox, QSV, VAAPI, AMF): Die Argumente sind nur durch Unit-Tests und den Probelauf im Container (alle fehlgeschlagen, wie erwartet) abgesichert.
- Optionales sicheres Remux, HEVC und AV1 (Experimentalstatus nicht begonnen), 2160p-Stufe.
- Profile Fast/Balanced/Quality kommen mit P5; bis dahin gilt `Legacy`.

## P5: Adminoberfläche

Seite `/Admin/Transcoding` (Ordnerregel „Administrator“, Antiforgery der Razor Pages). Die Einstellungen liegen nicht in `admin-settings.json`,
weil deren Speichern einen Neustart auslöst; `transcode-settings.json` wird zur Laufzeit neu gelesen (Prüfung höchstens alle 2 s).
Eine unlesbare oder ungültige Datei fällt auf die Standardwerte zurück, damit die Konvertierung nie blockiert.

Rangfolge: Deployment-Grenzen (Umgebung/Konfiguration) vor globaler Einstellung vor Standardwerten; das Auftragsprofil ist eine Momentaufnahme.
Ein Worker-spezifischer Wert (zwischen global und Auftrag) ist nicht umgesetzt.

Geprüft: Regeln, Speichern, Neuladen, Statistik, Diagnose, Abbrechen/Wiederholen/Neu konvertieren, API (angehalten, Konfiguration) in Tests.
Im Docker-Stack: Profil „Fast“ (nur 720 und 360), Anhalten und Freigeben, Betriebsart „Nur extern“ ohne Neustart.
Nicht geprüft: Die Seite selbst im Browser (die Admin-Einrichtung braucht ein interaktives Terminal), daher sind Darstellung und Formulare nur kompiliert.

Nicht umgesetzt: Auswahl der Scheduling-Strategien (LocalOnly, Balanced, HardwareFirst, Fastest, Manual) und Worker-spezifische Einstellungen (P6),
Anzeige von Worker, Encoder, Geschwindigkeit und ETA in der Videobibliothek (P7).

## P6: Externe Worker

Scheduling-Strategien (`LocalOnly`, `RemoteOnly`, `Balanced`, `HardwareFirst`, `Fastest`, `Manual`): `Scheduling.MayClaim` entscheidet, wer einen wartenden Auftrag übernehmen darf;
ein festgelegter Worker hat Vorrang, die Schonfrist für andere beträgt 60 s. Der Auftrag eines externen Workers auf lokalem Storage braucht `Workers:TransferEndpoint`,
sonst wird er nicht vergeben (statt fünf Versuche zu verbrennen). CLI, Schlüsselspeicher und Skripte siehe [doc/worker.md](../worker.md).
Gemessen (Einzelläufe, synthetisch): Registrierung, einmaliger Code, Auftrag über Übertragungsendpunkt, Abmelden; Benchmark 1,05 bzw. 1,19 Videosekunden je Sekunde bei 1 bzw. 2 parallelen Aufträgen (nicht verallgemeinerbar).

## P7: Status und Empfehlungen

Der Worker meldet Phase und Detail (`Downloading … Validating`). `TranscodeStatusView` ordnet Auftragszustand und Phase den Statusnamen zu
(Queued, Assigned, Downloading, Analyzing, CreatingPlayableMp4, EncodingHls, UploadingSegments, Validating, Ready, RetryScheduled, Failed, Cancelled).
Die Bibliothek zeigt Worker, Phase, Laufzeit, Versuch und eine als Schätzung gekennzeichnete Restzeit (Fortschritt ÷ gemessene Laufzeit, ab 5 % und 10 s).
„Bereit“ bleibt allein vom veröffentlichten Dateistatus abhängig. Empfehlungen entstehen nur aus Benchmarks und Laufzeiten abgeschlossener Aufträge und ändern nichts.
Offen: Die Anzeige wurde nicht gegen einen laufenden Stack geprüft; die Statusabfrage liest alle Aufträge (bei sehr vielen Aufträgen ein Optimierungsthema, nicht gemessen).

## P8: Abschluss

Dokumentation (`doc/worker.md`), ADR-020 bis ADR-028 und README. Es gibt keine Veröffentlichung und kein Azure-Deployment. Nach `main` zusammengeführt wurde am 2026-12-16 auf ausdrücklichen Wunsch.

## Entscheidungen

- Jobs und Worker liegen als JSON-Dokument mit ETag in Azure Table Storage; keine zusätzliche Infrastruktur.
- Ein Job je Quellversion (Speicheridentität, Blob, ETag). Jede Übernahme bekommt einen neuen Fencing Token und eine eigene Ausgabe-Generation.
- Worker-Schlüssel sind zufällige 256-Bit-Werte; gespeichert wird nur der SHA-256-Hash.

## Offen

- Siehe „Bekannte Grenzen“ in [doc/worker.md](../worker.md).

# Transcoder-Worker (`rvp-worker`)

Bebilderte Kurzfassung: [Hilfe, Abschnitte 7 und 8](hilfe.md#7-videokonvertierung-verwalten-admin).

Der Worker wandelt hochgeladene Videos in eine abspielbare MP4 und in adaptives HLS um. Er läuft entweder als Standard-Container im Docker-Stack
(automatisch) oder zusätzlich auf einem eigenen Rechner (macOS, Windows, Linux). Beide sprechen dieselbe Worker-API des Portals.

## Standard: Docker

`docker compose up -d --build` startet den Worker mit CPU-Kodierung (libx264). Er registriert sich selbst über eine Bootstrap-Datei im
gemeinsamen Volume `worker-bootstrap` (einmaliger Code, nur lesend eingebunden). Seine Identität liegt im eigenen Volume `worker-identity`,
sein Arbeitsverzeichnis und Quell-Cache im Volume `worker-work`. Er hat keinen Zugriff auf `portal.db`, DataProtection-Schlüssel oder
Azure-Administrationszugänge, läuft ohne Root, ohne Docker-Socket, ohne offene Ports und mit `cap_drop: ALL`.

| Variable | Bedeutung |
| --- | --- |
| `HLS_CPUS`, `HLS_MEMORY` | Ressourcengrenzen des Containers |
| `WORKER_NAME` | Anzeigename im Portal |
| `WORKER_MAX_JOBS` | gleichzeitige Aufträge |
| `WORKER_CACHE_SIZE_GB`, `WORKER_MIN_FREE_DISK_GB` | Cachegröße und Mindestplatz; darunter nimmt der Worker keine Aufträge an |
| `WORKER_HEARTBEAT_SECONDS`, `WORKER_POLL_INTERVAL_SECONDS` | Takt von Heartbeat und Auftragsabfrage |
| `WORKERS_MODE` | `Local` (Standard), `Hybrid`, `RemoteOnly` – zur Laufzeit auch in der Adminseite änderbar |
| `WORKERS_TRANSFER_ENDPOINT` | Storage-Adresse, die **externe** Worker erreichen (siehe unten) |

Zurück zum alten Verhalten: `docker compose -f docker-compose.yml -f docker-compose.legacy-transcoder.yml up -d --build`.

## Zusätzlicher externer Worker

### Voraussetzungen

- Das Portal muss per **HTTPS** erreichbar sein (http nur für `localhost` mit `--allow-insecure-localhost`).
- `ffmpeg` und `ffprobe` (Version 6 oder neuer empfohlen) im Pfad oder per `--ffmpeg`/`--ffprobe`. Fehlen sie, lädt `setup` bzw. `tools install` sie auf Windows x64 und Linux auf Nachfrage für den Benutzer herunter (siehe unten).
- Bei lokalem Storage (Azurite) muss `WORKERS_TRANSFER_ENDPOINT` auf eine vom Worker erreichbare Adresse zeigen. Docker-interne Namen und
  `localhost` werden nie an externe Worker gegeben; ohne erreichbare Adresse bekommt ein externer Worker keinen Auftrag.
- Plattformen (self-contained, kein .NET nötig): `linux-x64`, `linux-arm64`, `osx-arm64`, `osx-x64`, `win-x64`, `win-arm64`.
  Bauen: `scripts/worker/publish.ps1` oder `publish.sh` (Ergebnis unter `artifacts/worker/<RID>`).

### Download über die Oberfläche

Admin → *Videokonvertierung* → *Worker* → „Worker-Agent herunterladen“. Dort stehen die vorab gebauten Dateien (`scripts/worker/publish.*`) mit Größe und SHA-256.
Das Portal liest sie nur lesend aus `Workers:AgentDirectory` (im Compose-Stack `./artifacts/worker`, änderbar mit `WORKER_AGENT_DIRECTORY`). Ohne Dateien zeigt die Seite einen Hinweis.
Nach dem Anlegen eines Workers zeigt die Seite einmalig Worker-ID, Code und den passenden Befehl.
Der Agent selbst enthält keine Geheimnisse; erst der Code verbindet ihn.

### Verwaltung

Widerrufene externe Worker können in der Liste gelöscht werden. Die Storage-Adresse für externe Worker lässt sich unter *Allgemein* setzen und hat Vorrang vor `WORKERS_TRANSFER_ENDPOINT`.

### Betriebswerte im Portal

Jeder Heartbeat enthält gemessene Werte: CPU-Auslastung des Systems (Linux, Windows), RAM gesamt/frei (Linux, Windows), freier Plattenplatz, Cachegröße, laufende Aufträge, Laufzeit. Was auf einem System nicht messbar ist
(z. B. CPU und freier RAM unter macOS), erscheint als „n/v“, nie als 0. Fehlt ffmpeg, startet der Agent trotzdem, meldet „ffmpeg/ffprobe nicht gefunden“ und nimmt keine Aufträge an.
Im Container zeigt Linux die Werte des Docker-Hosts (CPU/RAM), nicht die Container-Grenzen.

### Geführte Einrichtung (empfohlen)

Die heruntergeladene Datei starten (Doppelklick oder `rvp-worker setup`), **ohne** Administrator- bzw. root-Rechte; mit erhöhten Rechten bricht die Einrichtung ab.
Abgefragt werden Portal-Adresse, Worker-ID und Code (unsichtbar), ffmpeg-Download, Tray oder Hintergrundbetrieb, Autostart und Sofortstart.
Alles liegt im Benutzerprofil: Windows `%LOCALAPPDATA%\rvp-worker\bin` und `HKCU\…\Run`; macOS LaunchAgent; Linux `~/.config/autostart` (Tray) oder `systemd --user`.
Ein Download je System genügt: Das Tray ist in der Agent-Datei enthalten und wird bei der Einrichtung entpackt. Die Einrichtung installiert Kommandozeile und Tray und macht `rvp-worker` für den Benutzer aufrufbar (Windows: Benutzer-PATH, sonst Link in `~/.local/bin`). Entfernen: `rvp-worker setup --remove` (Abmelden: `unregister`).

### Einrichtung von Hand

1. Admin → *Videokonvertierung* → *Worker* → Worker anlegen. Der **einmalige Registrierungscode** wird nur dort einmal angezeigt.
2. Auf dem Zielrechner: `rvp-worker register --portal https://… --worker-id <ID> --code <Code>`. Der Code wird atomar verbraucht; ein zweiter
   Versuch scheitert. Der danach erzeugte Schlüssel liegt im Schlüsselspeicher des Systems (siehe unten).
3. `rvp-worker doctor` prüft Verbindung, ffmpeg und Encoder; `rvp-worker run` startet den Worker.

### ffmpeg bereitstellen

`rvp-worker tools install` lädt auf Windows x64 sowie Linux x64/ARM64 einen fertigen ffmpeg-Build (BtbN/FFmpeg-Builds, GPL-Variante wegen libx264, ca. 100–150 MB) in das Worker-Verzeichnis
(`…/rvp-worker/tools`), prüft die SHA-256-Summe aus derselben Veröffentlichung und ändert weder PATH noch Systemverzeichnisse. Der Befehl läuft nur auf ausdrücklichen Aufruf.
Die Prüfsumme schützt vor beschädigten Downloads, nicht vor einem kompromittierten Anbieter. Für macOS und Windows ARM64 gibt es keinen automatischen Download:
ffmpeg selbst bereitstellen und mit `register --ffmpeg/--ffprobe` oder `FFMPEG_PATH`/`FFPROBE_PATH` angeben. Reihenfolge der Suche: Umgebungsvariable, Konfiguration, `tools`-Ordner, Suchpfad.

### Tray, Menüleiste und Benachrichtigungen

`rvp-worker-tray` läuft als normaler Benutzerprozess und führt den Worker selbst aus (Windows: Infobereich, macOS: Menüleiste, Linux mit Oberfläche: Statusleiste mit StatusNotifier-Unterstützung).
Das Kontextmenü zeigt Zustand, laufende Aufträge (Phase, Prozent, Geschwindigkeit, geschätzte Restzeit), Zähler und Encoder und bietet Anhalten/Fortsetzen, Portal öffnen, Ordner öffnen, Beenden.
Symbolfarbe: grün bereit, blau arbeitet, gelb angehalten, rot Problem. Registriert wird weiterhin mit `rvp-worker register`. Läuft schon ein Dienst, zeigt das Tray nur dessen Status.
Ohne Oberfläche arbeitet es wie `rvp-worker run --notify`. Autostart: `windows/worker.ps1 install -Tray -Binary <…tray.exe>`, `macos/worker.sh install-tray <Datei>`, `linux/worker.sh install-tray <Datei>`.
Benachrichtigungen (fertig, fehlgeschlagen, Verbindung): Linux über `notify-send`, macOS über `osascript`; unter Windows zeigt nur das Tray-Symbol den Zustand, es gibt keine Popups.
`rvp-worker status` zeigt denselben Zustand auf der Kommandozeile.

### Befehle aus dem Portal

Adminseite → Worker → „Befehle und Ausgabe“: doctor, Status, Benchmark, Encoder neu erkennen, Cache leeren, Anhalten, Fortsetzen. Es gibt keine freie Eingabe und keine Shell:
übertragen werden nur ein Name aus dieser festen Liste und begrenzte Zahlen; der Worker ruft dafür eigene Funktionen auf. Die Ausgabe ist auf 16 000 Zeichen begrenzt und von Steuerzeichen bereinigt.
Sie enthält bei doctor lokale Pfade (nur für Administratoren sichtbar). Abschalten auf dem Worker: `WORKER_REMOTE_COMMANDS=off`.

### Befehle

`register`, `run`, `doctor`, `tools install`, `benchmark [--jobs 1,2,4] [--seconds 20] [--report]`, `status`, `version`, `unregister`.
Der Benchmark nutzt ausschließlich synthetische Testdaten. Mit `--report` geht das Ergebnis an das Portal, das daraus nur Empfehlungen anzeigt.

### Dienst-Skripte (`scripts/worker/`)

| System | Skript | Mechanismus |
| --- | --- | --- |
| Windows | `windows/worker.ps1 install\|update\|start\|stop\|uninstall\|benchmark` | geplante Aufgabe des aktuellen Benutzers, eingeschränkte Rechte |
| macOS | `macos/worker.sh …` | launchd-Benutzer-Agent |
| Linux | `linux/worker.sh …` | systemd `--user` mit Härtung |

Alle laufen ohne Administrator-/Root-Rechte. Die Skripte wurden nur syntaktisch geprüft, nicht auf Zielsystemen installiert.

### Schlüsselspeicher

Windows: DPAPI (Benutzerbereich). macOS: Keychain. Linux: Secret Service (`secret-tool`), sonst Datei mit Modus 0600.
Konfiguration unter `%LOCALAPPDATA%\rvp-worker`, `~/Library/Application Support/rvp-worker` bzw. `~/.config/rvp-worker` (überschreibbar mit `RVP_WORKER_HOME`).
Schlüssel stehen weder in Logs noch in Git; das Portal speichert nur den SHA-256-Hash.

## Encoder

`libx264` (CPU) ist immer verfügbar. Hardware-Encoder (`nvenc`, `qsv`, `vaapi`, `amf`, `videotoolbox`) werden **nur verwendet, wenn eine echte Test-Kodierung
auf dem Gerät gelingt**; sonst fällt der Worker auf CPU zurück. HEVC/AV1 sind nicht Teil der Standardprofile. Es werden keine Annahmen über
Apple-Medien-Engines getroffen; was ein Mac tatsächlich leistet, zeigt nur `rvp-worker benchmark`.

## Bekannte Grenzen

- QSV wurde auf einem Windows-Laptop mit Intel-Grafik mit echten Aufträgen geprüft. Nicht mit echter Hardware geprüft: NVENC, VAAPI, AMF, VideoToolbox.
- Nicht geprüft: Azure Storage mit dem Worker, die Dienst-Skripte auf Zielsystemen, macOS-Keychain und libsecret.
- Nicht umgesetzt: sicheres Remux ohne Neukodierung, HEVC/AV1 als Option, 2160p, worker-spezifische Einstellungsebene, Rückstau-Meldung beim Upload.
- Reste abgebrochener Versuche (Ausgabe-Generationen) werden nur bei Löschung des Videos bereinigt.

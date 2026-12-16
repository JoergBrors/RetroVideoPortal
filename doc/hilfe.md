# Hilfe: retroVideoPortal Schritt für Schritt

Die Bildschirmfotos stammen aus einer lokalen Demo-Installation mit künstlichen Testdaten.

- [1. Installieren und starten](#1-installieren-und-starten)
- [2. Anmelden und Benutzer anlegen](#2-anmelden-und-benutzer-anlegen)
- [3. Video hochladen](#3-video-hochladen)
- [4. Videobibliothek und Konvertierung](#4-videobibliothek-und-konvertierung)
- [5. Video freigeben](#5-video-freigeben)
- [6. Video empfangen](#6-video-empfangen)
- [7. Videokonvertierung verwalten](#7-videokonvertierung-verwalten-admin)
- [8. Zusätzlichen Rechner als Worker einbinden](#8-zusätzlichen-rechner-als-worker-einbinden)
- [9. KI-Videoanalyse](#9-ki-videoanalyse-optional)
- [10. Probleme lösen](#10-probleme-lösen)

## 1. Installieren und starten

Voraussetzung: Docker Desktop (oder Docker Engine) mit Compose.

1. `.env.example` nach `.env` kopieren. Ports können dort geändert werden.
2. `./scripts/init-admin.ps1` (PowerShell) oder `./scripts/init-admin.sh` (Bash) ausführen. Das Skript baut und startet den Stack und fragt E-Mail-Adresse und Kennwort (mindestens sechs Zeichen) des ersten Administrators ab. Es gibt kein Standardkennwort.
3. Portal öffnen: <http://localhost:8080>. Test-Postfach (Mailpit): <http://localhost:8025>.

| Aktion | Befehl |
| --- | --- |
| Starten bzw. nach einem Update neu bauen | `docker compose up -d --build` |
| Stoppen (Daten bleiben erhalten) | `docker compose down` |
| ffmpeg im Docker-Worker aktualisieren | `docker compose build --pull --no-cache transcoder`, dann `docker compose up -d` |
| **Alles löschen** (Benutzer, Videos, Postfach – nicht umkehrbar) | `docker compose down -v` |

## 2. Anmelden und Benutzer anlegen

Auf der Startseite mit E-Mail-Adresse und Kennwort anmelden.

![Anmeldeseite](hilfe/bilder/01-anmelden.png)

Nach der Anmeldung zeigt die Startseite die Bereiche, die zur eigenen Rolle passen.

![Startseite eines Administrators](hilfe/bilder/02-startseite.png)

Administratoren legen unter **Benutzer & System** weitere Konten an (Rolle *Uploader* oder *Admin*). Das temporäre Kennwort wird nur einmal angezeigt und muss bei der ersten Anmeldung geändert werden. Unter *System- und Azure-Einstellungen* liegen die Laufzeitparameter; nach dem Speichern startet der Dienst neu.

![Benutzerverwaltung](hilfe/bilder/03-benutzer-system.png)

## 3. Video hochladen

1. **Upload** öffnen, Titel (und bei Bedarf Beschreibung) eingeben.
2. MP4- oder WMV-Datei auswählen oder auf die Fläche ziehen. Alternativ direkt mit Kamera oder Bildschirm aufnehmen. MOV/QuickTime wird abgelehnt.
3. Die Vorschaubilder entstehen lokal im Browser; eines davon wird als Vorschaubild markiert.

![Datei ausgewählt](hilfe/bilder/04-upload-auswahl.png)

4. **Upload starten**. Der Browser lädt direkt in den privaten Speicher. Pausieren, Fortsetzen und Abbrechen sind möglich.
5. Fertig ist der Upload erst, wenn „geprüft und Version gespeichert“ erscheint – die Prozentanzeige davor meldet nur der Browser.

![Upload abgeschlossen](hilfe/bilder/05-upload-fertig.png)

Der Knopf **Beschreibung vorschlagen** ist eine optionale Funktion und standardmäßig ausgeschaltet. Wird sie aktiviert und mit OpenAI betrieben, gehen Standbilder an diesen externen Dienst.

## 4. Videobibliothek und Konvertierung

Unter **Videos** stehen die eigenen Versionen. Nach dem Upload erzeugt ein Worker automatisch adaptives Streaming (HLS); der Fortschritt erscheint in der Spalte *Status/Aktion*, am Ende steht dort „Adaptives Streaming bereit“. WMV-Dateien werden zusätzlich in eine abspielbare MP4 umgewandelt.

![Videobibliothek](hilfe/bilder/06-videobibliothek.png)

- **Archivieren:** Bestehende Freigaben bleiben bis zu Ablauf oder Widerruf nutzbar.
- **Dauerhaft löschen:** entfernt das Video unwiderruflich.

## 5. Video freigeben

1. **Freigaben → Neue Freigabe erstellen**.
2. Video, Empfänger, Gültigkeit und Freigabemodus wählen. Im lokalen Testbetrieb sind nur `.test`-Adressen möglich; die Mail landet in Mailpit, nichts verlässt den Rechner.

![Freigabe erstellen](hilfe/bilder/07-freigabe-erstellen.png)

Die Übersicht zeigt Mailstatus, Zugriff, Wiedergabefortschritt und – falls verlangt – die Kenntnisnahme.

![Freigaben](hilfe/bilder/08-freigaben.png)

## 6. Video empfangen

Der Empfänger braucht kein Konto.

1. Link aus der E-Mail öffnen und **Einmalcode per E-Mail anfordern**.
2. Den sechsstelligen Code aus der zweiten E-Mail eingeben (zehn Minuten gültig, höchstens fünf Versuche).

![Einmalcode anfordern](hilfe/bilder/19-empfang-code-anfordern.png)

3. Das Video läuft im Browser. Die Qualitätsstufe passt sich der Leitung an. Darunter stehen Links für externe Player und zum Herunterladen – diese Links gelten kurz und sollten nicht weitergegeben werden.

![Wiedergabe](hilfe/bilder/20-empfang-player.png)

## 7. Videokonvertierung verwalten (Admin)

Menüpunkt **Videokonvertierung**.

### Allgemein

Betriebsart (*Lokal*, *Hybrid*, *Nur extern*), Verteilung auf mehrere Worker, Warteschlange anhalten und die Storage-Adresse für externe Worker.

![Allgemein](hilfe/bilder/09-konvertierung-general.png)

### Profile, Qualitätsstufen, Hardware

![Performance-Profile](hilfe/bilder/10-konvertierung-profiles.png)
![Qualitätsstufen](hilfe/bilder/11-konvertierung-quality.png)
![Hardware](hilfe/bilder/12-konvertierung-hardware.png)

### Worker

Status, Version, Encoder und gemessene Betriebswerte je Worker; darunter Agent-Download und Registrierung. Aktionen: *Deaktivieren* (bekommt keine Aufträge), *Auslaufen lassen* (laufende Aufträge beenden), *Widerrufen* (Zugang sperren; widerrufene externe Worker lassen sich danach löschen).

![Worker](hilfe/bilder/13-konvertierung-workers.png)

Unter **Befehle und Ausgabe** lassen sich feste Befehle an einen Worker senden: Prüfung (doctor), Status, Benchmark, Encoder neu erkennen, Cache leeren, Anhalten, Fortsetzen. Eine freie Eingabe oder Shell gibt es nicht. Die Ausgabe erscheint kurz danach (*Ausgabe aktualisieren*).

![Befehlsausgabe](hilfe/bilder/18-worker-befehle.png)

### Warteschlange, Speicher, Monitoring, Diagnose

![Job-Warteschlange](hilfe/bilder/14-konvertierung-queue.png)
![Temp-Speicher](hilfe/bilder/15-konvertierung-storage.png)
![Monitoring](hilfe/bilder/16-konvertierung-monitoring.png)
![Diagnose](hilfe/bilder/17-konvertierung-diagnostics.png)

## 8. Zusätzlichen Rechner als Worker einbinden

Ein eigener Rechner (z. B. mit GPU) kann Aufträge übernehmen. Er holt sie selbst beim Portal ab; am Zielrechner wird kein Port geöffnet.

### 8.1 Portal vorbereiten

1. Die Agent-Dateien müssen gebaut sein: `scripts/worker/publish.ps1` bzw. `publish.sh` (Ergebnis unter `artifacts/worker/`). Erst dann erscheint die Download-Tabelle.
2. **Allgemein:** Betriebsart *Hybrid* oder *Nur extern* wählen.
3. Ein Rechner, der nicht das Portal selbst ist, braucht HTTPS zum Portal. Die mitgelieferte Compose-Datei ist nur für lokale Tests gedacht und bindet alle Ports an `127.0.0.1`.
4. Bei lokalem Speicher (Azurite) braucht der Worker eine erreichbare Storage-Adresse. Diese unter *Allgemein* eintragen **und** Azurite dort lauschen lassen, z. B. in einer `docker-compose.override.yml`:

   ```yaml
   services:
     azurite:
       ports:
         - "192.168.0.1:${AZURITE_BLOB_PORT:-10000}:10000"
   ```

   Die IP ist ein Beispiel; einzusetzen ist die eigene, nur im vertrauenswürdigen Netz erreichbare Adresse. Danach `docker compose up -d`.

### 8.2 Registrieren

Unter **Worker → Externen Worker registrieren** einen Namen eingeben und **Registrierungscode erzeugen**. Die Seite zeigt Worker-ID und Code **nur einmal**. Nicht weitergeben und nicht fotografieren.

### 8.3 Installieren

1. Auf dem Zielrechner die Datei für das System herunterladen und die SHA-256-Summe vergleichen.
2. Ohne Administrator-/root-Rechte starten (Doppelklick oder `rvp-worker setup`; unter Linux/macOS vorher `chmod +x`).
3. Die Fragen beantworten: Portal-Adresse, Worker-ID, Code (Eingabe bleibt unsichtbar), ffmpeg-Download (ca. 150 MB, nicht unter macOS), Tray oder Hintergrundbetrieb, Befehl in der Kommandozeile, Autostart, jetzt starten.

Zu diesem Dialog und zum Tray-Menü gibt es keine Bildschirmfotos.

### 8.4 Im Alltag

Das Tray-Symbol zeigt den Zustand (grün bereit, blau arbeitet, gelb angehalten, rot Problem). Das Kontextmenü zeigt Version, Aufträge und Statistik und bietet Anhalten, Fortsetzen und Beenden.

| Befehl | Zweck |
| --- | --- |
| `rvp-worker doctor` | Verbindung, ffmpeg und Encoder prüfen |
| `rvp-worker status` | aktueller Zustand |
| `rvp-worker benchmark --report` | Leistung messen und ans Portal melden |
| `rvp-worker tools install` | ffmpeg nachladen |
| `rvp-worker setup --remove` | Autostart und Programme entfernen |
| `rvp-worker unregister` | Registrierung aufheben |

Mehr Einzelheiten: [Worker-Anleitung](worker.md).

## 9. KI-Videoanalyse (optional)

Sie ist zunächst aus. Cloudanbieter erhalten ausgewählte Einzelbilder und können Geld kosten.

**Admin, einmalig** (Menü *KI-Videoanalyse*):

![KI-Administration](hilfe/bilder/21-ki-administration.png)

1. *Modelle und Schlüssel*: Schlüssel des Anbieters eintragen und speichern.
2. *Einstellungen*: „KI-Analyse aktivieren“, Anbieter ankreuzen, für Cloudanbieter „Cloud-Verarbeitung erlauben“, „Ausgabe-Tokens“ 4000, Budget prüfen, speichern.

**Je Video** (*Videos → KI-Analyse*):

1. Datenschutzprofil wählen und speichern. „Privat“ (Vorgabe) lässt nur lokale Anbieter zu.
2. „Analyse starten“. Der Stand wird angezeigt; Cloudaufträge dauern oft 10 bis 20 Minuten.
3. Vorschläge prüfen, gewünschte Felder ankreuzen und übernehmen.

![KI-Ergebnis](hilfe/bilder/22-ki-ergebnis.png)

Im *Batch-Monitor* kann der Admin wartende Aufträge mit „Jetzt senden“ sofort abschicken. Mehr: [KI-Videoanalyse](AI-VIDEO-ANALYSIS.md) · [Fehlersuche](AI-TROUBLESHOOTING.md).

## 10. Probleme lösen

| Problem | Prüfen |
| --- | --- |
| Video bleibt ohne „Adaptives Streaming bereit“ | *Videokonvertierung → Job-Warteschlange* (Fehlerspalte) und *Worker* (online? deaktiviert? Warteschlange angehalten?) |
| Externer Worker bekommt keine Aufträge | Betriebsart, Storage-Adresse, Erreichbarkeit dieser Adresse, `rvp-worker doctor` |
| Kein Download im Portal | Agent-Dateien bauen (8.1) |
| GPU wird nicht genutzt | `rvp-worker doctor`: Nur Encoder, deren Probelauf gelingt, werden verwendet; Treiber aktualisieren |
| Azurite startet nicht nach Netzwerkänderung | IP in der Override-Datei anpassen oder Datei entfernen |
| Keine E-Mail | Mailpit öffnen; Empfänger muss auf `.test` enden |

Weiteres: [Troubleshooting](../docs/TROUBLESHOOTING.md).

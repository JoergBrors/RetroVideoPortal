# Projektanforderungen — 0.1.0

## Umsetzung

- ASP.NET Core 10 LTS Razor Pages, ASP.NET Core Identity, SQLite für Konten/Upload-Sitzungen, Azure Blob/Table Storage und lokal Azurite. Docker Compose startet Portal, Azurite und Mailpit mit persistenten Volumes.
- Anmelde-Landingpage; keine offene Registrierung. Admin legt Admins/Uploader mit temporärem Kennwort an. Kennwortwechsel beim ersten Login, Benutzer deaktivierbar, letzter Admin geschützt.
- Uploader dürfen nur eigene Videos und Freigaben verwalten. Upload als fortsetzbare MP4-Blockübertragung an einen privaten Temporärcontainer; serverseitige Containerprüfung, Größe, Hash und Übernahme in privaten Video-Container.
- Freigabe mit Empfängeradresse, Nachricht, Ablauf und Modus Nur Zustellung/Kenntnisnahme. SMTP-/Mailpit-Betrieb und Empfänger sind lokal auf `.test` beschränkt.
- Der Empfänger öffnet den persönlichen Link und fordert einen separaten sechsstelligen Einmalcode an. Code verfällt nach zehn Minuten, maximal fünf Fehlversuche, einmalige Verwendung; es wird nur ein HMAC gespeichert. Mailstatus und optionale Kenntnisnahme sind unabhängig.
- Die einmalige Freigabe kann nach erfolgreicher Codeprüfung kein zweites Mal eingelöst werden. Browserwiedergabe und ein optionaler Streaming-Link für externe Player sind bis zu fünf Minuten möglich; jede Anfrage prüft Widerruf und Ablauf.
- Videozugriff über privaten Portalendpunkt mit HTTP-Range statt öffentlichem Blob. Es gilt: bereits heruntergeladene Bytes oder ein externer Player-Cache lassen sich nicht zurückholen.

## Upload und mobile Nutzung

- Dateiauswahl, Drag & Drop, Fortschritt, Größe, Geschwindigkeit/Restzeit, Pause/Fortsetzen und Abbruch. Mobile Galerie-/Dateiauswahl und Kameraoption hängen vom Browser/OS ab.
- Standardlimit 2 GiB pro Datei, 10 GiB je Uploader; konfigurierbar. Standard-Blockgröße 8 MiB, vier parallele Blöcke, SAS 60 Minuten. Keine automatische Konvertierung.
- Nur Container und MP4-Brand werden geprüft. Die Implementierung verspricht keine H.264/AAC-Kompatibilität und macht keine vollständige Codec-/Malwareprüfung.
- Der Android-Share-Target-/PWA- und iOS-Share-Extension-Vorschlag ist nicht implementiert. Die frühere Demo markiert Betriebssystemaktionen als Simulation.

## Betrieb und Grenzen

- Lokale Compose-Ports nur an `127.0.0.1`; `.env.example` enthält keine Geheimnisse. Erststart via interaktivem `--init-admin`, ohne Standardzugangsdaten.
- Data-Protection-Schlüssel, HMAC-Key, SQLite und Storage müssen zusammen vertraulich gesichert werden. Keine echten Zugangsdaten, Dateien oder E-Mail-Adressen in lokaler Demo verwenden.
- Keine öffentliche Azure-Bereitstellung, kein externer SMTP-Versand, keine PWA, keine Zustell-Webhooks in 0.1.0.
- Für öffentlichen Betrieb sind HTTPS/Proxy-Härtung, geeignete Azure-Identität/Berechtigungen, externer Mailprovider, Backup/Restore, Aufbewahrung, Monitoring und Sicherheitsprüfung erforderlich.

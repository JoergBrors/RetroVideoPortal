# Roadmap

## 0.1.0 — lokale Demo

Identity/Rollen, Benutzerpflege, private MP4-Uploads und Versionen, OTP-Freigaben, Einmalfreigabe, Browser-/externer Player, Mailpit, Azurite, SQLite, Compose, Unit-Tests und Betriebsdokumentation.

## 0.2.0 — KI-Videoanalyse (umgesetzt, teilweise ungetestet)

Offen: je ein freigegebener Testlauf pro Cloudanbieter, Apple-Agent auf einem Mac bauen und prüfen, Messungen mit großen Videos.

Ideen danach: Szenenerkennung, periodisches Aufräumen verwaister Bilder, Suche über freigegebene Schlagwörter, Tonspur-Auswertung (eigene Datenschutzentscheidung).

## Nächste lokale Validierung

- Admin-Erstsetup, Benutzerrollen und erzwungener Kennwortwechsel im Browser durchspielen.
- Verschiedene MP4-Dateien, Abbruch/Resume, OTP-Fehlergrenzen, einmalige Einlösung, externer Player und Widerruf als E2E-Fälle testen.
- Persistenz nach Containerneustart sowie Backup/Restore der Volumes dokumentieren.
- Codec-Kompatibilität/Browsermatrix prüfen, ohne eine serverseitige Konvertierung vorwegzunehmen.

## Später, nur nach eigener Freigabe

- Azure-Produktivprofil mit Managed Identity, HTTPS/Reverse Proxy, Secretverwaltung, Backup, Monitoring und externer Mail.
- PWA, Android Share Target und native iOS Share Extension nach Gerätevalidierung.
- Zusätzliche Container/Codecs, Malwareprüfung oder Konvertierung nach eigener Produktentscheidung.

Es gibt keinen automatischen Veröffentlichungs- oder Azure-Deployment-Workflow.

# Implementierungs- und Abnahmestand 0.1.0

## Implementiert

- Razor-Webapp mit Landingpage-Anmeldung, Identity/Rollen, Einmal-Kennwortwechsel und Admin-Benutzerpflege.
- Private Videoablage, direkter Blockupload mit Resume, MP4-Brand-Prüfung, SHA-256, Archivübersicht.
- Link-/Codefreigabe, Ablauf/Widerruf, einmalige Einlösung, Mailpit, Kenntnisnahme und getrennte Statusanzeige.
- Browserplayer mit Range-Anfragen und kurzlebiger URL für externe Player.
- Compose-Stack mit Portal, Azurite, Mailpit und persistenten Volumes; Healthcheck und Admin-Erstsetup.

## Automatisierte Tests

`dotnet test RetroVideoPortal.slnx`: 12 Unit-Tests bestanden. Sie prüfen MP4-Brands/Boxgrenzen, geschützte Ticketgültigkeit und den OTP-Verbrauch einer einmaligen Freigabe. Das ersetzt keine vollständige Browser-/Sicherheitsprüfung.

## Vor Nutzung prüfen

1. Mit Docker Desktop `./scripts/init-admin.ps1` ausführen; Portal, `/health` und Mailpit öffnen.
2. Admin anlegen, Uploader anlegen, Kennwortwechsel durchspielen und Benutzer deaktivieren/aktivieren.
3. Echte Test-MP4 blockweise hochladen, Browser-Range-Wiedergabe testen, Sitzung pausieren/fortsetzen und Uploadgrenze prüfen.
4. An `.test`-Adresse teilen; Link im Mailpit öffnen, falschen und gültigen Code prüfen, Player in Browser und externem Player starten.
5. Einmalige Freigabe nach erfolgreicher Codeprüfung erneut öffnen; den Streaming-Link nach fünf Minuten und nach Widerruf testen.
6. Kenntnisnahme-Modus bestätigen; Mailstatus und Bestätigung unabhängig prüfen.
7. Portal/Azurite/Mailpit neu starten und Persistenz prüfen. Volumes nur gezielt löschen.

## Noch offene Verifikation

- Die Compose-Datei wurde syntaktisch mit `docker compose config` geprüft. Ein vollständiger Containerstart und browserbasierter E2E-Test benötigen Zugriff auf die Docker-Engine.
- Interoperabilität mit Azure Cloud Storage, externe Mailzustellung, Reverse-Proxy/HTTPS, Backups/Wiederherstellung, Codec-Kompatibilität und unabhängige Sicherheitsprüfung sind nicht abgenommen.
- Keine Veröffentlichung, kein Push und kein Azure-Deployment.

# Sicherheit

## Umfang

0.1.0 ist eine lokale Demo-/Entwicklungsanwendung. Docker Compose bindet seine Ports nur an `127.0.0.1`; die Konfiguration ist kein Produktionsprofil. Bitte keine echten Videos, Passwörter oder personenbezogenen Empfängeradressen in diesem Stand verwenden.

## Schutzmechanismen

- Identity-Kennwörter werden gehasht, Loginversuche gesperrt; temporäre Konten müssen beim ersten Login das Kennwort ändern.
- Die lokale Kennwortregel verlangt sechs Zeichen, ohne Zeichenklassen-Pflicht. Für öffentlichen Betrieb separat eine passende Richtlinie bewerten.
- Freigabelink-Tokens werden nur gehasht gespeichert. OTP-Werte werden als HMAC gespeichert, laufen nach zehn Minuten ab und sind nach höchstens fünf Fehlversuchen gesperrt.
- Blobcontainer sind privat. Uploads verwenden befristete SAS-Rechte für temporäre Blobs; der Server prüft Dateigröße, MP4-Brand und SHA-256 vor der Übernahme.
- Upload-SAS ist blobgebunden, Create/Write-only und auf höchstens 120 Minuten ab Sitzungsstart begrenzt; alte SAS können bis Ablauf weiterhin Stagingdaten schreiben. Der Cleanup wartet mit zusätzlicher Retention und löscht keine finalen Versionen.
- Finale Videoversionen liegen in einem getrennten privaten Container. Wiedergabe- und Download-SAS sind getrennt und Read-only. Produktive SAS verlangen HTTPS; Compose-Azurite verwendet HTTP nur lokal.
- Azure kann Entra Managed Identity oder zertifikatsbasierte Entra-App-Anmeldung verwenden. Der Private-Key bleibt Data-Protection-geschützt im Datenvolume; sein verschlüsselter PFX-Download wird einmalig angeboten. Sichern Sie das Datenvolume einschließlich Data-Protection-Schlüsseln.
- Entra-Storage-SAS sind User Delegation SAS. Admins können alle Delegation Keys widerrufen und beide Account Keys rotieren; dazu braucht die Azure-Identität die expliziten Storage-Managementaktionen. Eine Schlüsselrotation kann externe Anwendungen mit Account Keys unterbrechen.
- ASP.NET-Core-Rate-Limits sind global und per Zweck aktiv. Login, OTP, Mail, SAS, Uploadstatus/Fortschritt/Finalisierung und Wiedergabetelemetrie haben getrennte Limits; das Masterflag kann nicht deaktiviert werden. Login-Lockout und OTP-Versuchszähler bleiben zusätzlich wirksam.
- Abspielzugriff verwendet geschützte kurzlebige Tickets und einen Portal-Proxy mit Range-Unterstützung. Jede neue Anfrage prüft den Widerruf erneut.
- `.test`-Adressen und Mailpit verhindern Versand an echte Empfänger. Zugangsdaten, OTPs, Tokens und SAS-URLs gehören nicht in Logs oder Versionskontrolle.

## Bekannte Grenzen

- Externe Player-URLs sind Bearer-Geheimnisse und können bis zu fünf Minuten weitergegeben/wiederverwendet werden. Wiedergabe bereits geladener Daten lässt sich nicht zurückholen.
- Container-/Brandprüfung ist keine vollständige Codec-, Malware- oder Inhaltsprüfung.
- Vor öffentlichem Betrieb sind mindestens HTTPS und Proxyvertrauen, Azure-Identität, Secretverwaltung, externer Mailprovider, Backup-/Restoreverfahren, Monitoring, Aufbewahrung, Missbrauchsschutz, Datenschutzhinweise und unabhängige Sicherheitsprüfung zu ergänzen.
- Rate-Limit-Zähler sind pro App-Prozess. Für horizontale Skalierung ist ein verteilter Limiter erforderlich. Weitergeleitete IP-Header werden ohne explizite Trusted-Proxy-Konfiguration ignoriert. Policies ersetzen weder WAF noch Distributed Denial-of-Service-Schutz.

## Meldung

Bitte Sicherheitsprobleme vertraulich an die Projektverantwortlichen melden und keine Freigabetokens oder Empfängerinformationen in öffentlichen Tickets veröffentlichen. Dieses Repository definiert derzeit keinen öffentlichen Bug-Bounty- oder Incident-Response-Dienst.

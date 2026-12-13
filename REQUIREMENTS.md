# Anforderungen und Betriebsgrenzen

## Architektur

- ASP.NET Core Identity, SQLite, Azure Table Storage und private Azure Blob/Azurite-Container bleiben erhalten.
- Browser erhält nur auth/CSRF-geschützte Status- und blobgebundene zeitlich begrenzte SAS-Berechtigungen.
- Videodaten für Upload, Download, Streaming und HTTP Range laufen direkt zwischen Browser und Blob Storage.

## Upload und Telemetrie

- Server kontrolliert Dateigröße, Quota, Parallelität, Blockgröße, SAS-Rechte und Ablauffenster.
- Browserstatus wird gedrosselt und als unbestätigt gekennzeichnet; Server prüft Größe, Typ, ETag und begrenzte MP4-Signatur.
- Login, OTP, Mail, SAS, Uploadinitialisierung, Fortschritt, Status, Finalisierung und Playback haben getrennte, validierte Rate-Limit-Policies. Ein globaler Schutz bleibt aktiv; Login-Lockout und OTP-Versuchszähler bleiben erhalten.
- Browser-Fortschritt höchstens einmal je drei Sekunden pro Upload; pro Upload maximal eine laufende Fortschrittsanfrage und eine sequenzielle Statusabfrage.
- Portal-429 berücksichtigt `Retry-After`, endet nach begrenzten Wiederholungen und startet nie die vollständige Videotransmission erneut. Idempotente Finalisierung besitzt ein eigenes Budget.
- Verifizierungsstatus bleibt persistent und wiederaufnehmbar; Status-GETs liefern nur den gespeicherten Zustand und rufen Blob Storage nicht auf.
- Kenntnisnahme erfordert einen expliziten Klick. Playback-/Transferereignisse sind kein Beweis aufmerksamer Betrachtung.
- SAS-URLs und Secrets erscheinen nie in Logs, Telemetrie oder PcapToLLM-Exports.

## Analyse und Betrieb

- PcapToLLM bewahrt aggregierte Pflichtkennzahlen vor Einzelpaketen und benennt Kürzungen.
- Zero Window ist Beobachtung, keine Ursachenfeststellung.
- Keine echten Cloudkosten, Deployments, Produktionslasttests oder Änderungen an bestehenden Datenvolumes.
- Lokale Benchmarkdateien sind synthetisch und Ziele explizite Azurite-Benchmarkblobs.

Siehe [Uploadarchitektur](docs/UPLOAD_ARCHITECTURE.md), [Netzwerkanalyse](docs/NETWORK_ANALYSIS.md), [SAS-Sicherheit](docs/SAS_SECURITY.md).

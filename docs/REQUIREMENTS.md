# Anforderungen: Rate Limits und Uploadstatus

- Ein gemeinsamer restriktiver Limitzähler darf Fortschritt, Status und Finalisierung nicht gegeneinander aufbrauchen.
- Login, OTP-Verifizierung, E-Mail, SAS-Erstellung, Uploadinitialisierung, Fortschritt, Status, Finalisierung, Playback-Telemetrie und allgemeine API erhalten jeweils endliche konfigurierbare Policies.
- Authentifizierte Partitionen verwenden stabile Benutzer-IDs. Anonyme Partitionen verwenden die Client-IP. Ungeprüfte Proxyheader und frei wählbare Session-IDs sind keine vertrauenswürdigen alleinigen Schlüssel.
- Ein globales IP-Schutzlimit und ASP.NET Identity-Kontolockout bleiben aktiv; der globale Limiter ist nicht konfigurierbar deaktivierbar.
- Lokale Fortschrittsanzeigen bleiben flüssig, während Portalupdates aggregiert und maximal alle drei Sekunden gesendet werden. Je Upload darf höchstens eine Fortschrittsanfrage gleichzeitig laufen.
- Statusabfragen sind sequenziell, adaptiv, bei Hintergrundtabs pausiert und nach Endstatus gestoppt. Während des Blockuploads wird nicht zusätzlich gepollt.
- `Retry-After` in Sekunden oder als HTTP-Datum wird respektiert. Fallback verwendet endliches exponentielles Backoff mit Jitter. Wiederholungen schreibender Routen sind idempotent.
- Ein Portal-429 löst keine erneute Übertragung der Videodatei aus. Blobblöcke werden bei Storage-Retry mit gleicher Block-ID wiederholt.
- Blobverifizierung und `VERIFYING`-Status sind persistent und wiederaufnehmbar. Statusabfragen lösen keine Blob-Property-Anfrage aus.
- Rate-Limit-Logs nennen Route-Template, Policy, Korrelations-ID, Wartezeit und Komponente, jedoch niemals SAS, Query-Strings oder Anmeldedaten.

Die konfigurierte Route-/Policy-Matrix und bekannten Grenzen stehen in [RATE_LIMITING.md](RATE_LIMITING.md).

## Upload-SAS und Videoversionen

- Upload-SAS ist genau ein temporärer Blob mit ausschließlich erforderlichen Schreibrechten; Browser erhält weder Container-SAS noch Account-Key.
- Uploadpfade und finale Blobpfade werden serverseitig bestimmt. Finale Videos liegen in einem getrennten privaten Container.
- Upload-SAS hat kurze konfigurierbare Lebensdauer und maximale Gesamtlebensdauer. Bereits ausgestellte SAS gelten bis Ablauf weiter; erneute Ausstellung nach COMPLETED ist gesperrt.
- Quell-ETag- und Ziel-IfNoneMatch-Bedingungen verhindern, dass Finalisierung eine geänderte Quelle kopiert oder eine vorhandene finale Version überschreibt.
- Status FINALIZING ist getrennt von COMPLETED. Abschluss folgt erst nach geprüftem Ziel und persistiertem Videodatensatz.
- Playback- und Download-SAS sind getrennt, blobgebunden und Read-only. Sie werden erst nach Empfängerticket- und Freigabeprüfung ausgegeben.
- Cleanup wartet auf SAS-Ablauf plus Retention, wiederholt Staginglöschung und löscht keine finalen Versionen.
- Storage-seitiges WORM ist nicht aktiviert; ETags sind keine kryptografischen Datei-Hashes. Volle Emulator-/Race-/Performance-Abnahme ist separat erforderlich.

Details und konkrete Konfiguration: [SAS-Sicherheit](SAS_SECURITY.md), [Storage-Architektur](STORAGE_ARCHITECTURE.md), [Migrationsplan](MIGRATION.md), [ADR-018](ADR/ADR-018-sas-und-immutable-video-versions.md).

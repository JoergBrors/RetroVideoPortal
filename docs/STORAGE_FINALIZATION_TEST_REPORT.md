# Storage-Finalisierung: Testbericht

Stand: 2026-12-13. Alle Angaben beruhen auf tatsächlich ausgeführten lokalen Prüfungen. Azure, Azurite und ein großer Upload wurden nicht gemessen.

## Laufzeit- und Codebefunde

- Upload- und finale Video-Container werden privat angelegt. Bestehende Compose-Konfiguration erhält Namen video-temp und videos-private, um vorhandene Datensätze nicht ohne Migration ins Leere zeigen zu lassen.
- Browser erhält nur einen einzelnen Blob-SAS mit Create|Write im Staging-Container. Finale Leselinks werden nach Empfängerticket/Freigabe ausgegeben und sind Read-only.
- Finalisierung verwendet StartCopyFromUriAsync bis 512 MiB und StageBlockFromUriAsync plus CommitBlockList darüber. Source IfMatch und Destination IfNoneMatch werden verwendet.
- Status FINALIZING, erwartete/tatsächliche Größe, ETags, finale Version-ID und weitere Sitzungsmetadaten werden persistent geführt.
- Cleanup wartet nach letzter SAS-Ablaufzeit und Retention und kann wiederhergestellte Stagingblobs erneut löschen.

## Automatisierte lokale Prüfungen

| Prüfung | Ergebnis |
|---|---|
| Webprojekt Build ohne Restore | Bestanden, 0 Fehler; NuGet-Auditwarnung, da nuget.org nicht erreichbar war |
| Testprojekt ohne Restore | Bestanden, 25/25 |
| Share vor Uploadstatus COMPLETED gesperrt | Bestanden |
| SAS-Unit-Test: sr=b und nur Create/Write | Bestanden |
| SAS-Unit-Test: HTTPS und 30-Minuten-Laufzeit | Bestanden |
| SAS-Unit-Test: Verlängerung bleibt im 120-Minuten-Maximum | Bestanden |
| SAS-Unit-Test: Playback-/Download-SAS nur Read | Bestanden |
| SAS-Unit-Test: Download-Content-Disposition | Bestanden |
| Table-Entity-Roundtrip für neue Uploadmetadaten | Bestanden |

Die Unit-Tests konstruieren SAS-URLs mit künstlichem Azurite-Schlüssel, aber senden keine Storage-Requests.

## Nicht ausgeführte Abnahmetests

| Abnahmepunkt | Status |
|---|---|
| SAS schreibt nur vorgesehenen Blob | Nicht integriert getestet |
| Fremder Blob, Containerlisting, Lesen und Löschen mit Upload-SAS abgewiesen | Nicht integriert getestet |
| Alter Upload-SAS kann finale Version nicht überschreiben | Nicht integriert getestet |
| Stagingänderung parallel zur Kopie wird verhindert/erkannt | Nicht als Race-Test ausgeführt |
| Abgelaufener SAS wird storage-seitig abgewiesen | Nicht integriert getestet |
| Doppeltes Finalisieren erzeugt genau eine Videoversion | Nicht integriert getestet |
| Portalneustart während/asynchron nach Kopie | Nicht integriert getestet |
| Falsche Größe verhindert COMPLETED | Nicht integriert getestet |
| Range-/MP4-Streaming und Download-SAS in Azurite | Nicht integriert getestet |
| HTTP 429 ohne erneuten Datei-Upload | Nicht als End-to-End-Test ausgeführt |
| Frühere Freigabe und Kenntnisnahme bleiben versiongebunden | Nicht neu integriert getestet |
| Docker Compose/Azurite-Container erreichbar und gesund | Nicht ausgeführt: Docker Engine konnte über den lokalen Docker-Named-Pipe nicht erreicht werden |
| Synthetischer Upload von ungefähr 1 GiB und Netzwerk-Capture | Nicht ausgeführt |

## Performance, Storage und Netzwerk

Keine Messwerte für Uploaddauer, Kopierdauer, Durchsatz, Speicherverbrauch, Storagevolumen, HTTP 429 oder Portal-/Storage-Netzwerkverkehr verfügbar. Es wird keine Zahl geschätzt. Die Implementierung kopiert die Videobytes Storage-seitig; Netzwerk- und Ressourcenaussagen müssen mit laufendem Azurite oder einem freigegebenen Azure-Testsystem bestätigt werden.

## Bekannte Einschränkungen

- Azure/Azurite-Unterstützung für Copy-Conditions, Copy-Pending-Wiederaufnahme und große Bereichskopien ist mit der aktuell konfigurierten Emulatorversion nicht empirisch verifiziert.
- Ein alter Upload-SAS kann bis zum Ende seiner Lebensdauer temporäre Daten verändern; verzögerte Bereinigung begrenzt nur die dauerhafte Ablage.
- ETags sind keine kryptografischen Datei-Hashes.
- Keine Storage-seitige WORM-Richtlinie. Privilegierte Storage-Administratoren können finale Videos ändern.
- Orphan-Staging-Blobs werden in begrenzten Batches gelistet, erst nach Session-SAS-Maximum plus Retention betrachtet und nur gelöscht, wenn kein Tabellenrow zur Upload-ID existiert. Das Listing muss für sehr große Container noch hinsichtlich Paging-/Kostenverhalten gemessen werden.
- Vorhandene Container werden nicht umbenannt oder migriert.

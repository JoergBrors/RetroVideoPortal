# SAS- und Blob-Sicherheit

## Aktueller Ablauf

- Upload-Container und finaler Video-Container sind privat. Die bestehenden Compose-Defaults heißen video-temp und videos-private; die Namen sind konfigurierbar. Sie bleiben für bestehende lokale Daten erhalten. Eine Änderung der Namen benötigt eine geplante Migration.
- Der Portalserver erzeugt pro Upload eine serverseitige GUID und den Blobpfad {upload-id}/source.mp4. Der Dateiname des Benutzers wird nur in der Upload-Session gespeichert.
- Upload-SAS ist ein Blob-SAS (sr=b) im Upload-Container mit Create|Write, ohne Read, Delete oder List. Es enthält keinen Account-Key und kann keine anderen Blobnamen oder den finalen Container adressieren.
- Neue Upload-SAS gelten standardmäßig 30 Minuten. Erneuerungen sind nur für den authentifizierten Eigentümer im Zustand Uploading möglich und höchstens bis 120 Minuten nach Sitzungsstart. Produktiv-SAS verlangen HTTPS. Die lokale Compose-Entwicklungsumgebung setzt RequireHttps=false, weil Azurite dort über HTTP erreichbar ist.
- Streaming-SAS und Download-SAS sind getrennte, blobgebundene Lese-SAS im finalen Container. Sie besitzen nur Read, werden erst nach Prüfung des Empfängertickets und der aktiven Freigabe ausgestellt und laufen spätestens mit der Freigabe ab. Downloads erhalten Content-Disposition: attachment.
- Storage-SAS werden mit den serverseitigen Storage-Anmeldedaten signiert. Diese Zugangsdaten verlassen den Portalserver nicht. Azure-Blob-SDK-Logging, Inhalt-Logging und Distributed Tracing sind für den Blobclient deaktiviert; Anwendungscode protokolliert SAS-URLs nicht.

## Vor der Änderung festgestellter Istzustand

Der zuvor konfigurierte Upload-SAS war bereits auf einen einzelnen Blob (Resource="b") im privaten temporären Container beschränkt. Berechtigungen waren Create|Write, die Laufzeit 60 Minuten. Der Pfad wurde aus der serverseitig bestimmten Eigentümer-ID und einer GUID gebildet; ein frei gewählter Blobpfad war nicht möglich.

Der finale Blob lag bereits in einem getrennten privaten Container. Die Übernahme verwendete IfMatch auf der Quelle und IfNoneMatch am Ziel; große Dateien nutzten StageBlockFromUriAsync mit Quell-ETag-Bedingungen pro Bereich und prüften die Quell-ETag nach dem Commit. Die Prüfung las höchstens 64 KiB für den MP4-Header.

Bestätigte Schwäche: nach der Finalisierung war ein zuvor ausgestellter SAS bis zum Ablauf weiterhin berechtigt, temporäre Uploaddaten zu schreiben. Der damalige Code löschte die Staging-Datei sofort; ein gültiger SAS konnte sie wieder anlegen. Der getrennte finale Container und die Zielbedingung verhinderten, dass dieser SAS direkt eine registrierte finale Version änderte. Es gab jedoch keinen verzögerten, wiederkehrenden Cleanup für ein solches Wiederanlegen.

Es wurden keine SAS-Signaturen oder Storage-Keys in Anwendungscode-Logs gefunden. Vor der Änderung waren die Azure SDK Blobdiagnosen nicht explizit deaktiviert; sie sind nun für den Blobclient abgeschaltet. Eine vollständige externe Log-Sink- und Azure-Diagnoseprüfung ist nicht erfolgt.

## Finalisierung und Unveränderlichkeit

Der Portalserver prüft Blobtyp, erwartete und tatsächliche Größe, Content-Type, ETag und einen begrenzten MP4-Header. Der Browser überträgt die Videodaten direkt in den temporären Container. Die Kopie in den finalen Bereich bleibt storage-intern:

- bis 512 MiB wird StartCopyFromUriAsync mit Source IfMatch und Destination IfNoneMatch verwendet;
- darüber werden StageBlockFromUriAsync-Bereiche mit Source IfMatch geladen und mit Destination IfNoneMatch committet;
- nach der Übernahme werden Zielgröße, Typ, Content-Type, Ziel-ETag und MP4-Header geprüft;
- der Source-ETag wird im finalen Blob als Herkunftsmetadatum gespeichert; wenn unterstützt, wird die Copy-Operation-ID persistent abgelegt;
- FINALIZING wird persistent angezeigt. COMPLETED wird erst nach Speicherung des Videodatensatzes und Uploadstatus gesetzt.

Bei einer geänderten Quelle schlagen bedingte Storage-Aufrufe fehl oder die anschließende Quell-ETag-Prüfung verwirft die Zielkopie. Der Upload-SAS kann weiterhin den temporären Blob verändern, jedoch keine finale Videoversion. Die Anwendung erzwingt eindeutige finale Namen und überschreibt sie nicht. Dies ist anwendungsseitige Unveränderlichkeit, keine Storage-WORM-Richtlinie. Administratoren mit Storage-Zugriff können finale Blobs weiterhin ändern oder löschen.

## Widerruf, Aufbewahrung und Grenzen

Ein bereits ausgestellter Upload-SAS kann nicht einzeln widerrufen werden. Er kann den temporären Blob bis zu seinem se-Zeitpunkt beschreiben, auch nachdem der Portalstatus COMPLETED ist. Nach Abschluss stellt das Portal keinen neuen Schreib-SAS aus. Die finale Videoversion liegt in einem anderen Container und bleibt vom Upload-SAS getrennt.

Der Cleanup lässt aktive Verifizierung/Kopien aus. Für abgelaufene, abgebrochene, fehlgeschlagene und abgeschlossene Sessions wartet er mindestens bis zum späteren Wert aus Sessionablauf und zuletzt gespeicherter SAS-Ablaufzeit, zuzüglich konfigurierbarer Retention (Standard 24 Stunden). Danach löscht er Staging-Blobs wiederkehrend. Zusätzlich sucht er in begrenzten Batches nach alten Staging-Blobs ohne zugehörigen Upload-Tabellenrow; dafür wartet er maximale SAS-Laufzeit plus Retention seit der letzten Blobänderung ab. Das Wiederholen fängt Blobs ab, die ein noch gültiger alter SAS nach einer früheren Löschung wieder angelegt hat. Finale Videoversionen werden nie durch diesen Cleanup gelöscht.

Ein Blob-SAS erzwingt kein eigenes maximales Objektvolumen. Portalprüfung, Dateigrößenlimit, fünf aktive Sessions pro Benutzer, SAS-Ausgabelimit, Kontingent und verzögerter Cleanup begrenzen Missbrauch nur teilweise. Azure Storage kann vor der nachträglichen Verifizierung mehr Daten annehmen als die deklarierte Dateigröße; für ein hartes Echtzeit-Limit wäre eine andere Upload-Architektur oder eine Storage-seitige Policy nötig.

Azurite- und Azure-Integration sind abhängig von der tatsächlich eingesetzten Version. Die bedingten SDK-Aufrufe bauen, aber ihre Race- und Großdatei-Eigenschaften wurden in dieser Umgebung nicht mit laufendem Azurite oder Azure gemessen. Keine öffentliche Containerfreigabe, keine WORM-Richtlinie, keine kostenpflichtige Azure-Ressource und keine Migration bestehender Daten wurde aktiviert.

Konfiguration, Tests und offene Abnahmebedingungen: [Umsetzungsbericht](SAS_SECURITY_IMPLEMENTATION_REPORT.md), [Finalisierungstestbericht](STORAGE_FINALIZATION_TEST_REPORT.md), [Uploadarchitektur](UPLOAD_ARCHITECTURE.md), [ADR-018](ADR/ADR-018-sas-und-immutable-video-versions.md).

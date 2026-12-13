# Storage-Architektur

## Container

Der Portalserver erstellt zwei private Container. Der temporäre Container enthält Staging-Uploads, der finale Container registrierte Videoversionen. Bestehende Compose-Installationen verwenden aus Kompatibilitätsgründen video-temp und videos-private. Neue Namen sind mit Storage:Containers:Uploads und Storage:Containers:Finalized einstellbar. Ein Wechsel bei bestehenden Tabelleninhalten benötigt eine explizite Migration, die hier nicht ausgeführt wird.

Lokale Compose-Container verwenden persistente Azurite-Volumes; diese Implementierung ändert oder löscht keine Volumes. Der Browser erreicht Azurite über den veröffentlichten localhost-Port. Das Portal erreicht den Storage-Service über das Docker-Netzwerk. Storage-interne Kopierquellen werden mit einer portalinternen Adresse und blobgebundenem Read-SAS signiert. In Azure müssen Portal und Storage denselben privaten Blob-Endpunkt erreichen können.

## Upload und Finalisierung

Der Browser schreibt per Blob-SAS nur in einen temporären Blob. Der Portalserver prüft Blob-Eigenschaften und ein begrenztes MP4-Headerfenster. Kopieroperationen werden vom Storage-Dienst ausgeführt. Kleine Uploads nutzen StartCopyFromUriAsync; bei großen Dateien werden Bereiche serverseitig aus der Quelle in Zielblöcke übernommen und konditional committet. Es wird keine vollständige Datei über den Portalserver transportiert.

Source IfMatch bindet Kopieraufrufe an die geprüfte Quellversion. Destination IfNoneMatch schützt vor dem Überschreiben bereits vorhandener Zielblobs. Bei mehrteiliger Übernahme wird die Quell-ETag nach dem Commit nochmals geprüft; eine Änderung führt zur kontrollierten Ablehnung. Das ETag ist ein Storage-Versionsmerkmal, kein kryptografischer Datei-Hash.

Nach Abschluss bleibt der Staging-Blob bis zum SAS-Ablauf plus Retention bestehen. Der periodische Cleanup entfernt temporäre Daten, nicht finale Versionen. Das schützt die Wiederherstellung und erlaubt die erneute Bereinigung, falls ein alter SAS nach einer früheren Löschung wieder einen Staging-Blob erstellt.

## Grenzen

StartCopyFromUriAsync und StageBlockFromUriAsync kompilieren gegen die verwendete Azure.Storage.Blobs SDK-Version 12.27.0. Laufzeitunterstützung durch die konfigurierte Azurite-Version und Azure wurde in dieser Ausführungsumgebung nicht mit Integrationstests geprüft. Insbesondere Asynchronität, ETag-Races und 1-GiB-Durchsatz bleiben offen, bis lokale Container erreichbar sind. Details im [Finalisierungstestbericht](STORAGE_FINALIZATION_TEST_REPORT.md).

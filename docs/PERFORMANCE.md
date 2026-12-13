# Performance- und Messbericht

## Tatsächlich verfügbare Mitschnittdaten

Der vorhandene, bereits anonymisierte Export `PcapToLLM/output/dddd_streaming` enthält 53.925 Pakete, 22 directional flow groups, 1.068.355.889 beobachtete Frame-Byte, 1.065.980.581 TCP-Payload-Byte und 177,943522 Sekunden analysierten Zeitraum. Zuvor berichtete Auswertung der Capture-Metadaten ordnete vier parallele Client→Azurite Uploadflüsse mit rund 1,067 GB und rund 39,66 Sekunden zu (etwa 215 Mbit/s, beobachtete Spitze rund 254 Mbit/s). Das sind Angaben aus dem vorhandenen Exportkontext und keine neu reproduzierte Benchmarkmessung.

Der bestehende Export berichtet 24 Retransmissionen, 3.296 Window-Full-Marker, 3.248 Zero-Window-Marker, vier Resets, 60 Duplicate ACKs, 61 Lost-Segment-Marker und 58 Out-of-Order-Marker. Die Messung belegt nicht, warum Empfangsfenster geschlossen waren. Der Durchschnitt 5,73 MiB/s und die 10-Sekunden-Spitze 30,29 MiB/s beziehen sich auf den gesamten 177,94-Sekunden-Capturezeitraum, nicht allein auf die 39,66-Sekunden-Uploadphase.

Der alte Export entfernte durch Budgetkürzung HTTP-Einzelereignisse und alle zuvor vorhandenen Durchsatzzeilen. Deshalb lassen sich HTTP-Status, Range-Requests und Azure-Block-Commits daraus nicht nachträglich verifizieren. Die Original-PCAPNG-Datei liegt nicht als analysierbare Eingabe vor. Diese Implementierung wurde mit synthetischen Testcaptures getestet; die Produktionsmesswerte wurden nicht neu erzeugt.

## Konfiguration und Grenzen

PcapToLLM schreibt standardmäßig Zeitreihen in 1-Sekunden-Buckets; unterstützt werden 0,1 / 0,25 / 0,5 / 1 / 5 / 10 Sekunden. Frame-Byte, TCP-Payload und vom TShark-Retransmission-Flag geschätzte eindeutige Payload werden getrennt ausgegeben. Ein Capture kann durch Paketverlust, Capture-Filter, Checksum/Segmentation Offload und Aufnahmeort beeinflusst werden.

Portal-Uploadwerte in `appsettings.json` sind vorsichtige Testvorschläge, keine optimalen Produktionseinstellungen: Parallelität 4, Blockgröße 8 MiB, fünf Wiederholungen, 1 s Backoffbasis, maximal 30 s Backoff und 120 s Blocktimeout. Browserfortschritt wird alle 3 s aggregiert gemeldet; Polling beginnt nur während Verifizierung und wächst adaptiv bis 15 s. Diese Limits vermeiden den früheren gemeinsamen 30-Requests-Bucket, belegen aber noch keinen realen 1-GiB-Durchsatz. Browser-XHR-Upload und direkter HTTP-CLI-Benchmark verhalten sich verschieden. Die CLI-Messung gilt nicht als Browser-Performance.

Docker Compose verwendet persistente Named Volumes für Portal, Azurite und Mailpit; Ports sind an Loopback gebunden. Es sind keine CPU- oder RAM-Limits festgelegt. Docker Engine war für diesen Lauf nicht erreichbar, daher wurden keine aktuellen Container-, WSL2-, Datenträger- oder CPU-Metriken erhoben. Es wurden weder Volumes verändert noch Lasttests ausgeführt. Lokale Azurite-Ergebnisse lassen sich nicht auf Azure Blob Storage übertragen.

Für Benchmarks: siehe [Benchmarkanleitung](../tools/benchmarks/README.md). Für erneute PCAP-Aufnahme und Analyse: [Netzwerkanalyse](NETWORK_ANALYSIS.md).

## HTTP-429-Änderung

Der bisherige Code begrenzte zusammen alle Upload-API-Routen auf 30 Anfragen pro Minute und Benutzer. Das historische Netzwerkmitschnitt-Ergebnis von 31 POST, 17 GET und 17 Antworten mit Status 429 passt zu dieser Policy, bestätigt aber nicht deren Herkunft. Die ursprünglichen Antwortheader bzw. die Original-PCAPNG-Datei liegen für diese Implementierung nicht vor. Neue Grenzwerte und ein exakter Routenplan stehen in [RATE_LIMITING.md](RATE_LIMITING.md). Ein neuer Referenzupload mit Anfragezahlen, 429-Zahl, Blob-Properties-Aufrufen und gemessener Dauer wurde nicht ausgeführt; die Änderung meldet deshalb keine Nachherwerte.

## SAS- und Finalisierungsänderung

Direkter Browserupload bleibt blobgebunden. Die Kopie zwischen temporärem und finalem Container wird weiterhin storage-intern ausgeführt; Portal erhält nur Properties, einen begrenzten Headerbereich und Statusantworten. Eine zusätzliche 1-GiB-Messung, CPU/RAM-Beobachtung, Netzwerk-Capture und tatsächliche temporäre Speicherbelegung wurden für diese Änderung nicht erhoben. Der Stagingblob bleibt bis Ablauf aller Upload-SAS plus Retention vorhanden; dadurch kann temporärer Storage länger belegt sein. Retention ist konfigurierbar und der Cleanup wiederholt die Löschung. Siehe [Finalisierungstestbericht](STORAGE_FINALIZATION_TEST_REPORT.md).

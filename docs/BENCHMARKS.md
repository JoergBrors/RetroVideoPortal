# Benchmarks

Die reproduzierbaren lokalen REST/CLI-Werkzeuge liegen in `tools/benchmarks`. Sie prüfen Varianten A–G mit Blockgrößen 4/8/16/32 MiB und Parallelität 1/2/4/8 sowie synthetische Größen 10/100/500 MiB und 1/2 GiB. Upload standardmäßig dreimal, Downloads wählbare Parallelität und Rangegröße. Dockerstats können mit `Collect-DockerMetrics.ps1 -Samples 12 -IntervalSeconds 5` über die Laufzeit aufgezeichnet werden. Gemessen wird direkte HTTP-Kommunikation; es ist weder Browser- noch Azure-SDK-Nachweis.

Skripte setzen einen explizit angegebenen lokalen Azurite SAS-Endpunkt und einen dedizierten `rvp-benchmark-*` Blob voraus. Diese Umgebung war beim Implementierungslauf nicht verfügbar; deshalb wurden keine Benchmarkläufe durchgeführt. `docker stats --no-stream` ist eine Momentaufnahme. Für Zeitkorrelation Snapshot vor, während und nach einem Lauf erfassen. Named Volumes bleiben unangetastet.

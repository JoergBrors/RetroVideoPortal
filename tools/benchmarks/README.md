# Lokale Upload- und Download-Benchmarks

Die Skripte messen direkte HTTP-Block- und Range-Anfragen zu einem **lokalen Azurite-Benchmark-Blob**. Sie sind ein CLI/REST-Baseline-Test, kein Browser- und kein Azure-SDK-Benchmark. Produktive Hosts werden durch die Localhost-Prüfung abgewiesen.

## Vorbereitung und Aufrufe

Erzeuge im lokalen Testkonto einen dedizierten Blob mit dem Namen `rvp-benchmark-<kennung>` und stelle eine SAS mit den nötigen Lese- und/oder Schreibrechten aus. Den vollständigen URL-Wert nur als PowerShell-Parameter übergeben; Skripte und Ergebnisdateien speichern ihn nicht. Upload benötigt Create/Write, Download Read. Das Ziel ist bewusst ein eigens benannter Benchmark-Blob, der durch den Upload überschrieben wird. Es wird kein vorhandener Portal- oder Videoblob angesprochen.

```powershell
.\Run-UploadBenchmark.ps1 -SasUrl $localWriteSas -SizesMiB 10,100 -Repetitions 3
.\Run-DownloadBenchmark.ps1 -SasUrl $localReadSas -SizesMiB 10,100 -Concurrency 4 -BlockMiB 8
.\Collect-DockerMetrics.ps1 -Output .\results\compose.csv
.\Compare-Benchmarks.ps1 -InputPath .\results\upload.csv,.\results\download.csv
```

Für die vollständige Matrix die Skripte ohne `-SizesMiB` ausführen; Upload enthält Varianten A–G und standardmäßig drei Wiederholungen. Größen sind synthetische, nur lokal erzeugte Nullbyte-Dateien und werden nach dem Test entfernt. Upload-/Downloadergebnisse und Docker-Snapshots werden lokal als CSV/JSON erzeugt. `BlobConfirmationSeconds` ist die Dauer bis zur erfolgreichen Blocklist-Commit-Antwort.

Die Kennzahl für Prozessspeicher ist eine Vorher/Nachher-Differenz des PowerShell-Prozesses. Docker Block-I/O und Network-I/O kommen separat aus `docker stats --no-stream`; es werden keine Ressourcen zurückgesetzt. Fehlgeschlagene Anfragen werden nur gezählt, nicht mit URL oder Antworttext protokolliert.

SAS-URLs sind geheime Bearer-Zugangsdaten. Nicht in Kommandozeilen-Historien oder Tickets speichern; bevorzugt den Wert aus einem kurzlebigen geheimnisgeschützten PowerShell-Aufruf beziehen. Die Befehlszeile kann durch das Betriebssystem sichtbar sein.

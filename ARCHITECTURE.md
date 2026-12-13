# Architekturübersicht

## Portal

```text
Browser -- auth/status/metadata --> ASP.NET Core Portal --> SQLite / Azure Table Storage
Browser <====== direkte Video-Bytes und Range ======> private Azure Blob Storage / Azurite
```

Das Portal autorisiert und gibt zeitlich begrenzte Blob-SAS aus. Upload wird in einem temporären Container blockweise übertragen und serverseitig kontrolliert in den privaten Videocontainer übernommen. Streaming/Download verwendet blobgebundene Read-SAS.

Fortschritt, Status, Finalisierung und SAS-Ausstellung besitzen getrennte Endpunkte und Rate-Limit-Budgets. Der Browser aggregiert Fortschritt, wartet den Blob-Commit ab und finalisiert idempotent. Persistente `VERIFYING`-Claims können nach Prozessneustart per ETag wiederaufgenommen werden; ein Status-GET fragt Blob-Eigenschaften nicht erneut ab. Siehe [Policy- und Uploaddiagnose](docs/RATE_LIMITING.md).

## Netzwerkdiagnose

`PcapToLLM` führt TShark lokal aus, aggregiert zeilenweise in temporärer SQLite und exportiert anonymisierte Allowlist-Metadaten. P0/P1-Aggregate bleiben bestehen; Details werden nach Priorität gekürzt. Analyseprofile, Vergleich und lokale Benchmarkhinweise siehe [Netzwerkanalyse](docs/NETWORK_ANALYSIS.md).

## Dauerhafte Einschränkungen

- Bereits ausgegebene SAS kann bis zum Ablauf weiter funktionieren.
- Browserbytes und Videoereignisse sind clientgemeldet.
- MP4-Brandprüfung ist keine Vollständigkeits-/Dekodierprüfung.
- Azurite und lokale Benchmarkwerte sind nicht mit Azure-Produktionsleistung gleichzusetzen.

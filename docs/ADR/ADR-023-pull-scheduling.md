# ADR-023: Pull-basiertes Scheduling

- Status: umgesetzt; am 2026-12-16 auf ausdrücklichen Wunsch nach `main` zusammengeführt (nicht veröffentlicht, kein Azure-Deployment)
- Datum: 2026-12-15
- Zusammenhang: [Architektur](../../doc/architecture/distributed-transcoder.md), [Worker](../../doc/worker.md), [ADR-019](ADR-019-konvertierung-und-adaptives-streaming.md)

## Ausgangslage

Externe Worker stehen hinter NAT und haben keine eingehenden Ports.

## Entscheidung

Worker holen Aufträge (`jobs/claim`) mit Backoff und Jitter. Die Warteschlange liegt in Table Storage; die Übernahme ist eine ETag-Transition mit Lease (90 s), Fencing Token und höchstens 5 Versuchen. Strategien (LocalOnly, RemoteOnly, Balanced, HardwareFirst, Fastest, Manual) entscheiden serverseitig, wer übernehmen darf.

## Folgen und Grenzen

Latenz bis zur Übernahme entspricht dem Abfrageintervall. Mit Azurite-ETags getestet; Verhalten auf echtem Azure Table Storage ist nicht geprüft.

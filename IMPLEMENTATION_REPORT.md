# Implementierungsbericht: Netzwerk- und Performance-Optimierung

## Ausgangslage

Beide Projekte waren vorhanden. PcapToLLM hatte bereits lokale Flow-/Zeitreihenaggregation begonnen, der vorherige Export hatte aber HTTP-Details und Durchsatzzeilen vollständig gekürzt. Das Portal hatte direkte SAS-Blockuploads, serverseitige MP4-Prüfung, Playback und private Blobcontainer; Uploadwerte und Statusfortschritt waren teilweise fest im Browser festgelegt. Die Konversation lieferte zusätzlich einen anonymisierten Capture-Export, aber keine Original-PCAPNG-Datei.

## Implementiert

- **PcapToLLM:** HTTP-Status-/Request- und Azure-Operationssummen, Zero-Window-Phasen, TCP-Fehler-/Verbindungsaufbau-Metadaten, bidirektionale Serviceklassifizierung, adaptive throughput buckets, Stream-/Servicezeitreihen, Profile und Vergleichs-CLI. P0-Aggregate werden profilunabhängig geschrieben; Einzelereignisse werden budgetgesteuert gekürzt. Intern verarbeitete URL/Block-ID-Werte werden nicht in Artefakte geschrieben.
- **Portal:** serverseitig gelieferte Uploadparallelität, Blockgröße, Retry, Backoff, Timeout und Progressintervall; summierte parallele Browser-XHR-Bytes; gedrosselte Statusmeldungen als `ClientReported`; explizite `TRANSFER_COMPLETED`/`VERIFYING`/`COMPLETED` Zustände; Upload-ID als idempotente Versions-ID und Wiederverwendung einer kompatibel verifizierten vorhandenen Zielversion.
- **429-/Statusoptimierung:** gemeinsame 30-Anfragen-Uploadpolicy in eigenständige Login-, OTP-, E-Mail-, SAS-, Initialisierungs-, Fortschritts-, Status-, Finalisierungs-, Playback- und allgemeine Policies aufgeteilt; zusätzlicher globaler Schutz bleibt aktiv. Fortschrittsupdates alle 3 s, sequenzielles adaptives Verifizierungspolling, `Retry-After`-Retry und persistente ETag-geschützte Verifizierungsclaims implementiert. Status-GET fragt Blob-Eigenschaften nicht neu ab.
- **Betriebsunterlagen:** lokale Loopback REST-Benchmarkskripte, Netzwerkanalyse-/Upload-/Streaming-/SAS-/Telemetriedokumente, ADRs, README/Arbeitsregeln/Anforderungen/Architektur und Berichte.

## Geänderte Bereiche

`PcapToLLM/src/pcap_to_llm`, `PcapToLLM/config/profiles`, `PcapToLLM/tests`, `PcapToLLM/Run.ps1`, Portal Core/Infrastructure/Web Upload- und Storagekomponenten, `tests/RetroVideoPortal.Tests`, `tools/benchmarks`, `docs`, Root-Dokumente. Vorbestehende Änderungen in diesem Workspace bestanden bereits vor dem Auftrag; sie sind nicht dem Optimierungslauf zugerechnet.

## Verifikation und offene Arbeit

Siehe [TEST_REPORT.md](TEST_REPORT.md) und [PERFORMANCE_REPORT.md](PERFORMANCE_REPORT.md). Docker-/Azurite-End-to-End-Matrix A–G und Browser-/Netzwerkaufzeichnungen sind mangels verfügbarer Docker Engine/Benchmark-SAS nicht ausgeführt. Die lokale Performance bleibt daher unbewertet. Die drei reproduzierbaren Upload-, Streaming- und Download/Kenntnisnahme-Abläufe stehen in [Abnahmeszenarien](docs/ACCEPTANCE_SCENARIOS.md).

# ADR-014: Konfigurierbare Uploadparameter und lokale Benchmarks

- Status: angenommen.
- Ausgangslage: Browser hatte feste Retry-/Backoffwerte; Parallelität und Blockgröße waren serverseitig konfiguriert.
- Entscheidung: Server liefert Parallelität, Blockgröße, Retryzahl, Backoff, Requesttimeout und Fortschrittsintervall in der Sitzungsantwort. Benchmarkmatrix A–G bleibt explizit Testkonfiguration.
- Alternativen: Starre JavaScriptwerte; auf Azurite-Ergebnis für Azure schließen.
- Begründung: Einstellungen sind lokal abstimmbar und SDK-/REST-/Browsermessungen werden getrennt.
- Konsequenzen: Browser-XHR-Blockupload nutzt Portalvorgaben; REST-CLI misst nur lokalen direkten Blobverkehr.
- Einschränkungen: Werte sind nicht als optimal nachgewiesen; Engine nicht erreichbar, kein Lastlauf.
- Test: Konfiguration durch Startantwort, synthetische Benchmarks nur bei dediziertem Loopback-Ziel.

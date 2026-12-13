# PcapToLLM Netzwerk-Analyse

PcapToLLM verarbeitet lokal über TShark und gibt nur explizit erlaubte Metadatenfelder aus. Paket-Payloads, vollständige URLs, HTTP-Header, SAS-Token, Cookies, Authorization-Werte, Blobnamen und Block-IDs werden nicht exportiert. HTTP-URI/Host dürfen intern für Azure-Klassifizierung ausgewertet werden und werden nicht als Rohwert gespeichert.

## Analyseprofile und Zeitreihen

Profile `performance`, `tcp-windows`, `azure-upload`, `azure-download`, `azure-streaming`, `docker-performance`, `connection-failures` und `full` sind verfügbar. Aggregierte Zusammenfassungen für Verbindungen, HTTP-Status, Zeitreihen und TCP-Fenster werden auch bei Profilen mit niedriger Ereignisgrenze erzeugt. Ereignisdetails bleiben budgetbegrenzt; Kürzungen stehen im Manifest. `compact`, `standard`, `detailed`, `extended`, `unlimited` entsprechen geschätzten 5k, 20k, 50k, 100k beziehungsweise keinem Tokenlimit. Schätzung: Textzeichen/3,5, kein Modelltokenizer.

```powershell
.\Run.ps1 -Input .\input\upload.pcapng -Profile azure-upload -BucketSeconds 1
.\Run.ps1 -Input .\input\streaming.pcapng -Profile azure-streaming -MaxTokens 50000 -BucketSeconds 0.5
.\Run.ps1 -Input .\input\capture.pcapng -Profile tcp-windows
.\Run.ps1 -Compare .\output\test_a, .\output\test_b -Output .\output\comparison
```

Vergleich akzeptiert Analyseordner oder mindestens zwei PCAP-Dateien. Der Rohmitschnittvergleich nutzt das `performance`-Profil. Unterschiedliche Filter, Capture-Punkte, Zeitbereiche, TShark-Versionen und Aufnahmebedingungen verhindern oft eine direkte Aussage.

## TCP-Fenster

`tcp_windows.json` aggregiert pro gerichteter TCP-Verbindung Signalzahlen, Zeitfenster, Dauer, Anteil an beobachteter Verbindungsdauer, Datenvolumen und Vorher/Nachher-Payload. `tcp_windows.csv` enthält Phasen; `tcp_window_events.jsonl` begrenzte Ereignisbeispiele. Wiederholte Anzeigen innerhalb einer Phase bilden keine weiteren Phasen. Eine Phase ohne im Capture beobachtetes positives Window-Update ist als unvollständig markiert. Die Dauer ist dann nur die im Mitschnitt beobachtete Dauer.

Ein Zero Window ist eine TCP-Anzeige des Empfängers. Daraus allein folgen weder Storage- noch Platten-, Docker-, Host- oder Netzwerkfehler. Ursachen erfordern korrelierte Host-, Prozess-, Container- und Storage-Messungen.

## Dienst- und HTTP-Klassifikation

Dienstlabels gelten für beide Richtungen des beobachteten Streams. Die Exportdateien nennen Evidenz. DNS/TLS-SNI/HTTP-Host-Zuordnung ist stärker als lokale konfigurierte Ports; Portklassifikation bleibt eine Heuristik und beweist weder Dienstidentität noch erfolgreiche Operation. Bei verschlüsseltem HTTP lautet Sichtbarkeit `unknown_due_to_tls_encryption`.

HTTP Status, Methode, Content-Length/Range, Range-Anfragen, Accept-Ranges und beobachtete Request/Response-Zeit werden zusammengefasst. Bloboperationen werden nur bei sichtbarer HTTP-Methode/URI klassifiziert. Ein erfolgreicher Put-Block beweist keinen erfolgreichen Blocklist-Commit oder vollständigen Blob.

## Wiederholte Aufnahme

1. Mit Wireshark/Npcap am Client und optional Portal-/Storage-Host aufnehmen; Quell-PCAP außerhalb des Exportordners unverändert halten.
2. Upload, Streaming mit Pausen/Seek und Download/Kenntnisnahme als getrennte Mitschnitte aufzeichnen.
3. Zeit, Capture-Punkt, Filter, Größen, Docker-/Host-Konfiguration und TShark-Version dokumentieren.
4. Lokal mit dem passenden Profil exportieren und `manifest.json`, `REPORT.md`, Aggregate sowie Warnungen gegen Budgetkürzung kontrollieren.

Bei fehlender Capture-Berechtigung den Prozess manuell starten und den Mitschnitt mit Capture-Punkt und Grenzen als solcher kennzeichnen.

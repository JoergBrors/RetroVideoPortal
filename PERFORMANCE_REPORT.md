# Performancebericht

## Vorhandene Capture-Messwerte

Ein vorhandener Metadatenexport protokolliert 53.925 Pakete, 22 gerichtete Flows, 11 TCP-Streams, 1.068.355.889 beobachtete Frame-Byte, 1.065.980.581 TCP-Payload-Byte und 177,943522 Sekunden Capturedauer. Die vorherige Auswertung ordnete vier parallele Uploadflüsse, rund 1,067 GB und 39,66 Sekunden zu (circa 215 Mbit/s, Spitze circa 254 Mbit/s). Diese Werte wurden aus vorhandener Analyseinformation übernommen, nicht neu gemessen.

Die alte Zeitreihe ergab 5,725769 MiB/s Durchschnitt und 30,293131 MiB/s Spitzenwert über Capture-Buckets. Sie ist nicht mit der spezifischen Uploadphase vergleichbar. Die alte Ausgabe hatte keine Durchsatzpunkte mehr und `http.accept_ranges` war nicht verfügbar; HTTP-Status/Range/Commit wurden nicht verifiziert.

## Neue Ausgabemöglichkeiten

PcapToLLM erzeugt 100 ms bis 10 s Zeitreihen, Frame-/Payloadvolumen, Retransmission-bereinigte Schätzungen, pro Stream/Dienst Richtungen, Capturepausen, parallele Streams und TCP-Fensterdauer. Werte werden bei fehlender Sichtbarkeit als unbekannt ausgewiesen.

## Keine neuen Benchmarkwerte

Die Docker Engine war wegen nicht erreichbarer Docker-API nicht verfügbar. Kein `docker stats`, Azurite-Upload/-Download, WSL2-I/O- oder Browserbenchmark lief. Es wurden keine vorhandenen Volumes geändert. Die Benchmarkparameter sind Vorschläge; direkte HTTP-CLI-Messungen wären kein Browser- oder Azure-SDK-Nachweis. Storage-, CPU-, Docker- und Betriebssystemursachen für Zero Window bleiben Hypothesen.

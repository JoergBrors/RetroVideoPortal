# Drei lokale Abnahmeszenarien

Alle Durchläufe verwenden Docker Desktop mit lokalem Compose, synthetische MP4-Dateien, `.test`-Adressen und Mailpit. Capture-Aufnahmen separat starten und stoppen, damit Upload-, Streaming- und Downloadverkehr getrennt exportiert werden. PCAPNG-Dateien nur lokal und unverändert speichern. Aufnahmeberechtigung am jeweiligen Rechner voraussetzen.

## A — Direkter Upload

1. Portal/Azurite/Mailpit starten, Admin anmelden und Uploader zuweisen.
2. Synthetische gültige MP4 (mindestens 100 MiB) erstellen und Capture `capture_upload.pcapng` am Browserclient starten.
3. Video über Portal auswählen, Upload starten, zwischenzeitlich pausieren/fortsetzen und bis zum bestätigten Abschluss warten.
4. Capture stoppen. Portalstatus muss `COMPLETED` zeigen; Table meldet Bytes nur als `ClientReported`, Videoeintrag hat servergeprüfte Größe/ETag. Browsernetzwerk muss parallele Blob-`Put Block`-/Blocklist-Requests an Azurite zeigen; Portal empfängt nur Metadaten/Status.
5. Exportieren: `.\Run.ps1 -Input .\capture_upload.pcapng -Profile azure-upload -Output .\output\upload -BudgetMode detailed`.

## B — Streaming, Pause und Seek

1. Neues Capture `capture_streaming.pcapng` am Empfängerclient beginnen.
2. Empfänger autorisieren, HTML5-Player starten, pausieren, zwei Positionen anspringen und fortsetzen. Empfängeroberfläche/Mailpitdaten nicht als Netzwerkbeweis verwenden.
3. Capture stoppen. Netzwerk muss direkte Storage-GET/Range-Anfragen zeigen, kein Portalstream. Telemetrie muss Play/Pause/Buffering/Seek/Position getrennt von Downloadbytes abbilden. Bei TLS-HTTP bleibt die Operation gegebenenfalls unbekannt.
4. Exportieren: `.\Run.ps1 -Input .\capture_streaming.pcapng -Profile azure-streaming -Output .\output\streaming -MaxTokens 50000`.

## C — Download und ausdrückliche Kenntnisnahme

1. Neues Capture `capture_download_ack.pcapng` beginnen; Empfängerfreigabe öffnen und vorgesehenen Download starten, soweit Browser/Produktfunktion ihn anbietet.
2. Download abschließen oder unterbrechen und Zustand notieren. Danach separat den Button „Zur Kenntnis genommen“ betätigen.
3. Capture stoppen. Prüfen, dass Transfer-/Wiedergabestatus die Kenntnisnahme nicht automatisch setzen; nur der separate POST/Klick darf sie bestätigen. Bytes bleiben clientgemeldet oder unbekannt.
4. Exportieren: `.\Run.ps1 -Input .\capture_download_ack.pcapng -Profile azure-download -Output .\output\download -BudgetMode detailed`.

Für jeden Export `manifest.json`, `REPORT.md`, `http_summary.json`, `http_status_codes.json`, `throughput.csv`, `tcp_windows.json`, `azure_operations_summary.json` sowie vorhandene HTTP-/Azure-Details prüfen. Exportdateien enthalten nur Metadaten, keine SAS-URLs oder Medienbytes. TShark kann verschlüsselte HTTP-Felder nicht klassifizieren. Capture-Punkt, Filter, Hostlast und Zeitfenster protokollieren; der bisherige Arbeitslauf hat mangels erreichbarer Docker Engine keine dieser Aufnahmen erzeugt.

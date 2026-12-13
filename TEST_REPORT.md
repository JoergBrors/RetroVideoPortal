# Testbericht

## Ausgeführt

- PcapToLLM: `PYTHONPATH=src python -m unittest discover -s tests -v` — **16 Tests bestanden**, darunter synthetischer TShark-Capture, Budgetkürzung großer Detailarrays bei Erhalt der Pflichtaggregate, Profil-Allowlist, bidirektionale lokale Dienstklassifizierung, TCP-Zero-Window-Phasendauer, Secret-/URL-Redaktion, HTTP-/Azure-Aggregat und Vergleichsdateien.
- Portal: `dotnet test tests/RetroVideoPortal.Tests/RetroVideoPortal.Tests.csproj --no-restore` — **21 Tests bestanden**, darunter Grenzen für Upload-Options und Persistenz des Verifizierungs-Leasezeitpunkts.
- Portal-Web: `dotnet build src/RetroVideoPortal.Web/RetroVideoPortal.Web.csproj --no-restore` — **Build erfolgreich, 0 Fehler**.
- Upload-Frontend: `node --check src/RetroVideoPortal.Web/wwwroot/js/upload.js` — **Syntaxprüfung bestanden**.
- Benchmarkskripte: PowerShell Parserprüfung aller Skripte und .NET-Hilfstypkompilierung bestanden. Keine Netzwerkanfrage wurde dabei ausgeführt.
- PowerShell-Vergleichsentrypoint erzeugte mit zwei temporären synthetischen Ordnern `comparison.json`, `comparison.csv` und `COMPARISON_REPORT.md`; `node --check` bestätigte die Upload-JavaScript-Syntax.
- PcapToLLM-PowerShell-CLI analysierte einen synthetischen leeren Capture mit Profil `tcp-windows` und 250-ms-Bucket; die Pflichtaggregate wurden in einem Temp-Verzeichnis erzeugt und wieder entfernt.

## Nicht ausgeführt

- Direkter Azurite-Blockupload/-download, Range-/Streaming, Storage-Verifikation, abgelaufene SAS und Wiederholung/Abbruch über Compose: Docker Engine war nicht erreichbar; keine Benchmark-SAS wurde bereitgestellt.
- Drei Ende-zu-Ende-PCAP-Szenarien (Upload, Streaming, Download/Kenntnisnahme): Originalcapture und aktiver lokaler Stack fehlten. Kein Capture wurde neu erstellt.
- Persistenz über Containerneustart: bewusst nicht ausgeführt, um vorhandene persistente Daten nicht anzutasten.
- Frontend-Browserautomation/Netzwerkmitschnitt: nicht eingerichtet.
- HTTP-429-Integration, vier parallele Blocktransfers, mehrere gleichzeitige Sessions und synthetischer 1-GiB-End-to-End-Upload: nicht ausgeführt; dafür ist ein erreichbarer, isolierter Docker-/Azurite-Stack erforderlich. Kein echter Upload und keine Produktionslast ausgeführt.
- Portal-Neustart während `VERIFYING`, Recovery-Dienstabfrage der Azure Table Storage, tatsächlicher Blob-`GetProperties`-Aufrufzähler sowie 429-/Retry-After-Simulation über HTTP: nicht ausgeführt. Die Unit-Tests validieren Konfiguration und persistente Recovery-Metadaten, nicht den Cloud-/Compose-Ablauf.
- Post-Änderungs-PCAP und Referenzmessung von Anfragezahlen, 429, Uploaddauer und Verifizierungsdauer: nicht ausgeführt. Daher werden keine Nachher-Messwerte behauptet.

## Testwarnungen

Dotnet meldete `NU1900`, weil die NuGet-Sicherheitsmetadatenquelle in dieser Umgebung nicht erreichbar war. Der Build und alle verfügbaren Tests liefen mit vorhandenem Restorecache. Das ist keine Aussage zur aktuellen Paketverwundbarkeit.

# PcapToLLM

Lokales Windows-Werkzeug für kompakte, anonymisierte Metadatenberichte aus PCAP/PCAPNG-Dateien. Die Originalaufnahme wird nur lesend mit TShark ausgewertet; Paket-Payloads werden weder gespeichert noch exportiert. Es gibt keine Cloud- oder KI-API.

## Voraussetzungen und Installation

- Windows 10/11, PowerShell 5.1 oder neuer
- Python 3.11 oder neuer
- Wireshark/TShark (Setup prüft PATH und übliche Installationspfade)

Im Ordner `PcapToLLM`:

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\Setup.ps1
```

Setup erstellt `.venv`, registriert das lokale Paket über eine `.pth`-Datei ohne Abhängigkeiten oder Netzwerkzugriff, prüft TShark-Felder und führt Tests aus. Fehlende Programme werden nur mit dem ausdrücklich angeforderten `-InstallDependencies`-Schalter via WinGet gesucht/installiert.

## Nutzung

```powershell
.\Run.ps1
.\Run.ps1 -Input '.\input\aufnahme.pcapng' -Profile general
.\Run.ps1 -Input '.\input\aufnahme.pcapng' -Profile azure-blob -Output '.\output\azure'
.\Run.ps1 -Input '.\input\aufnahme.pcapng' -Filter 'tcp.stream == 5' -MaxPackets 5000
.\Run.ps1 -Input '.\input\aufnahme.pcapng' -Profile streaming -MaxTokens 20000 -CreateZip
.\Run.ps1 -Input '.\input\aufnahme.pcapng' -Profile tcp-windows -BucketSeconds 0.25
.\Run.ps1 -Input '.\input\aufnahme.pcapng' -Profile azure-upload -BudgetMode detailed
.\Run.ps1 -Compare '.\output\case_a', '.\output\case_b' -Output '.\output\comparison'
```

Profile: `general`, `errors`, `azure-blob`, `streaming`, `dns`, `tls`, `docker`, `performance`, `tcp-windows`, `azure-upload`, `azure-download`, `azure-streaming`, `docker-performance`, `connection-failures`, `full`. Details stehen in [docs/USAGE.md](docs/USAGE.md). Anonymisierung ist standardmäßig eingeschaltet. `-NoAnonymize` ist eine bewusste Ausnahme. `-IncludeHostnames` erlaubt DNS/TLS-Hostnamen ausdrücklich im Export und kann vertrauliche interne Namen offenlegen.

## Ausgabe

P0-Dateien `http_summary.json`, `http_status_codes.json`, `throughput_summary.json`, `throughput.csv` und `tcp_windows.json` werden profilunabhängig erzeugt. Weitere Profile liefern `http_requests.jsonl`, `azure_operations.json`, `azure_operations_summary.json`, `tcp_windows.csv`, `tcp_window_events.jsonl`, `throughput_by_stream.csv`, `throughput_by_service.csv`, `services.json`, `service_flows.json`, `connection_attempts.json` und `ipv4_ipv6_summary.json`. Vergleich erzeugt `comparison.json`, `.csv` und `COMPARISON_REPORT.md`. Die geschätzte Tokenzahl ist eine Längenheuristik, keine modellgenaue Zählung. Beim Überschreiten der Grenzen werden ganze Detaildatensätze gemäß Profilpriorität gekürzt und im Manifest gezählt; Pflichtinformationen werden nicht stillschweigend entfernt.

## Tests und Bereinigung

```powershell
.\Test.ps1
.\Clean.ps1 -RemoveOutput
.\Clean.ps1 -RemoveEnvironment
```

Jede Löschung fragt einzeln nach Bestätigung. Das Verzeichnis `input` wird nie gelöscht. Siehe [docs/SECURITY.md](docs/SECURITY.md) und [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md).

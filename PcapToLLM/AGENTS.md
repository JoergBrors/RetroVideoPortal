# Projektregeln

- Verarbeitung und Speicherung bleiben lokal; keine Netzwerk- oder KI-API.
- Originalmitschnitte sind Eingaben und werden nie überschrieben oder durch Clean gelöscht.
- Exportiere nur explizite Felder aus `SAFE_FIELDS` in `profiles.py`; Profile dürfen diese Allowlist nicht erweitern.
- Keine Paket-Payloads, vollständigen URLs, Header, Credentials oder Zuordnungstabellen exportieren.
- Große Dateien zeilenweise durch TShark verarbeiten; begrenze Detailereignisse und nutze temporäre SQLite-Aggregation.
- Pflichtaggregate für HTTP, Durchsatz, TCP-Fenster und Verbindungen behalten; Kürzungen im Manifest festhalten.
- Zero Window als beobachtetes Empfangsfensterereignis behandeln, nicht als Ursachenbeweis. Dienstlabels mit Evidenz ausweisen.
- Führe Unit-Tests über `Test.ps1` aus und dokumentiere Einschränkungen.
- Systemsoftware nur installieren, wenn der Nutzer `Setup.ps1 -InstallDependencies` ausdrücklich aufruft.

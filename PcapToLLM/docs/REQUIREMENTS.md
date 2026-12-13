# Anforderungen und Umsetzung

| Anforderung | Umsetzung |
|---|---|
| Windows 10/11, Python 3.11+, PowerShell | PowerShell-Skripte, Python-CLI |
| Lokale Analyse, keine KI-API | TShark lokal, keine Netzwerkverbindung aus Python |
| Große Mitschnitte | zeilenweises TShark-Parsing, SQLite-Fluss-/Zeitaggregation |
| Profilgesteuerte Felder | JSON-Profile gegen feste `SAFE_FIELDS`-Allowlist |
| Datenschutz | IP- und Host-Pseudonyme standardmäßig, Secret-Filter, Abschlussscan |
| LLM-Export | priorisierte JSON/JSONL/CSV/Markdown-Aggregate, Prompt, optional geprüftes ZIP |
| Windows-Aufruf | Run/Setup/Test/Clean PowerShell-Skripte und VS-Code-Tasks |

Dienstlabels gelten bidirektional und enthalten Evidenz. HTTP-/Azure-Operationskorrelation gelingt nur bei sichtbarem unverschlüsseltem HTTP; TLS-Inhalte werden nicht entschlüsselt. TCP-Fensterphasen und Durchsatz sind beobachtungsbasiert und beweisen keine Anwendungslatenz, vollständige Übertragung oder Ursache.

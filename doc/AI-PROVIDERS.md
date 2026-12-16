# Anbieter

Schlüssel stehen in Umgebungsvariablen (`.env`, nie in Git) und erreichen weder Browser noch Worker.

| Anbieter | ID | Ausführung | Details |
| --- | --- | --- | --- |
| Google Gemini | `gemini` | Batch | [Gemini](AI-GOOGLE-GEMINI.md) |
| OpenAI | `openai` | Batch | [OpenAI](AI-OPENAI.md) |
| Azure AI Foundry | `azure` | Batch | [Azure](AI-AZURE-FOUNDRY.md) |
| Apple Intelligence | `apple` | lokal (macOS-Agent) | [Apple](AI-APPLE-INTELLIGENCE.md) |
| Mock | `mock` | lokal, nur Test (`AI_MOCK_PROVIDER=true`) | liefert feste Texte |

**Keiner der echten Anbieter wurde gegen den Dienst getestet**; geprüft sind Anfrageformat und Antwortverarbeitung mit nachgebildeten Antworten.

## Strategien
| Strategie | Auswahl |
| --- | --- |
| Disabled | nichts |
| LocalOnly | nur lokale |
| LocalFirst (Standard) | lokale zuerst; ist ein lokaler Anbieter aktiviert, gibt es ohne „Cloud-Ersatz“ keinen Wechsel in die Cloud |
| LowestCost | nach Katalogpreis; unbekannter Preis zuletzt |
| BestQuality | feste Rangfolge `azure, openai, gemini, apple` (keine Messung) |
| GoogleOnly, OpenAIOnly, AzureOnly, AppleOnly | genau dieser |
| Manual | nur die ausdrückliche Wahl beim Start |

Eine ausdrückliche Anbieterwahl beim Start gilt unabhängig von der Strategie; Datenschutzprofil, Cloudfreigabe und Aktivierung gelten immer. Nach dem Senden wird der Anbieter nie gewechselt.

Der Verbindungstest auf der Adminseite fragt nur Metadaten ab und löst keine Modellanfrage aus.

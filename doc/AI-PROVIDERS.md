# Anbieter

Modell, Azure-Ziel und API-Schlüssel lassen sich auf der Adminseite unter *Modelle und Schlüssel* pflegen oder über Umgebungsvariablen (`.env`, nie in Git) setzen. Werte aus der Oberfläche haben Vorrang und gelten ohne Neustart. Schlüssel werden nur entgegengenommen, verschlüsselt in `ai-providers.json` auf dem Datenvolume gespeichert und nie wieder angezeigt; sie erreichen keinen Worker. Wird der Azure-Endpoint geändert, muss der Schlüssel neu eingegeben werden.

| Anbieter | ID | Ausführung | Details |
| --- | --- | --- | --- |
| Google Gemini | `gemini` | Batch | [Gemini](AI-GOOGLE-GEMINI.md) |
| OpenAI | `openai` | Batch | [OpenAI](AI-OPENAI.md) |
| Azure AI Foundry | `azure` | Batch | [Azure](AI-AZURE-FOUNDRY.md) |
| Apple Intelligence | `apple` | lokal (macOS-Agent) | [Apple](AI-APPLE-INTELLIGENCE.md) |
| Mock | `mock` | lokal, nur Test (`AI_MOCK_PROVIDER=true`) | liefert feste Texte |

**Gegen den echten Dienst gelaufen ist nur Gemini** (2026-12-16, Inline-Batch). OpenAI und Azure sind nur mit nachgebildeten Antworten geprüft.

## Strategien
| Strategie | Auswahl |
| --- | --- |
| Disabled | nichts |
| LocalOnly | nur lokale |
| LocalFirst (Standard) | lokale zuerst; ist ein lokaler Anbieter aktiviert, gibt es ohne „Cloud-Ersatz“ keinen Wechsel in die Cloud |
| LowestCost | nach Katalogpreis; unbekannter Preis zuletzt |
| BestQuality | feste Rangfolge `azure, openai, gemini, xai, apple` (keine Messung) |
| GoogleOnly, OpenAIOnly, AzureOnly, XaiOnly, AppleOnly | genau dieser |
| Manual | nur die ausdrückliche Wahl beim Start |

Eine ausdrückliche Anbieterwahl beim Start gilt unabhängig von der Strategie; Datenschutzprofil, Cloudfreigabe und Aktivierung gelten immer. Nach dem Senden wird der Anbieter nie gewechselt.

Der Verbindungstest auf der Adminseite fragt nur Metadaten ab und löst keine Modellanfrage aus.

## xAI Grok

- Anbieter-ID `xai`, Standardmodell `grok-4.7`, Schlüssel und Modell auf der Adminseite oder per `XAI_API_KEY` / `XAI_MODEL` (Compose).
- Transport: Batch-API von `https://api.x.ai/v1` (Batch anlegen, Anfragen einzeln hinzufügen, Status, Ergebnisse); fester Zielhost, keine Weiterleitungen. Es gibt keine Löschfunktion für Batches in der Dokumentation, die Bereinigung entfällt.
- Verarbeitung laut Dokumentation in den USA (ein EU-Endpunkt wurde nicht gefunden); das Portal führt den Anbieter deshalb als nicht EU-Region.
- Preis im Katalog: 1,60 / 4,80 USD je 1 Mio. Tokens (Eingabe/Ausgabe, Batch). Das sind die Standardpreise 2,00 / 6,00 USD abzüglich der dokumentierten 20 % Batch-Rabatt, selbst gerechnet; die Seiten tragen kein Datum.
- Nicht belegt, beim ersten echten Lauf zu prüfen: das Bildformat `image_url` im Batch-Chat-Format (die Bildanleitung zeigt das Responses-Format), das Feld für Fehlertexte im Ergebnis (`error` oder `error_message`) und ob Denk-Tokens in `completion_tokens` enthalten sind (das Portal addiert `reasoning_tokens` vorsichtig, falls vorhanden).
- Bisher nur mit synthetischen Testantworten geprüft; es lief noch keine echte Anfrage.

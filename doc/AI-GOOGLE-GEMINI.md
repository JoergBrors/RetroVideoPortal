# Google Gemini

| Variable | Bedeutung |
| --- | --- |
| `GEMINI_API_KEY` | API-Schlüssel |
| `GEMINI_MODEL` | Standard `gemini-3.1-flash-lite` |

`batchGenerateContent` (v1beta): bis 15 MB inline, sonst JSONL über die File API; hochgeladene Dateien werden danach gelöscht. Keine Tools, kein Grounding. Verarbeitung gilt als **global** und ist damit für „Nur EU“ nicht zulässig.

Preise: [Kostenkontrolle](AI-COST-MANAGEMENT.md).

Am 2026-12-16 mit `gemini-3.1-flash-lite` erfolgreich gelaufen (Inline-Batch, 35 Bilder). Ein Lauf scheiterte, weil die Antwort bei 1500 Ausgabe-Tokens abgeschnitten wurde; „Ausgabe-Tokens“ auf mindestens 4000 setzen.

**Noch ungeprüft:** der Weg über die File API (über 15 MB), Abbrechen, Abschalten von „Thinking“, die Genauigkeit der angenommenen 1100 Bild-Tokens.

Doku: <https://ai.google.dev/gemini-api/docs/batch-api> (leitet auf aistudio.google.com weiter).

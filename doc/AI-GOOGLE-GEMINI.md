# Google Gemini

| Variable | Bedeutung |
| --- | --- |
| `GEMINI_API_KEY` | API-Schlüssel |
| `GEMINI_MODEL` | Standard `gemini-3.1-flash-lite` |

`batchGenerateContent` (v1beta): bis 15 MB inline, sonst JSONL über die File API; hochgeladene Dateien werden danach gelöscht. Keine Tools, kein Grounding. Verarbeitung gilt als **global** und ist damit für „Nur EU“ nicht zulässig.

Preise: [Kostenkontrolle](AI-COST-MANAGEMENT.md).

**Vor dem ersten echten Einsatz prüfen** (auf den gelesenen Seiten nicht belegt): Feldnamen für den JSON-Modus, Form der Ergebnisdatei je Schlüssel, HTTP-Methode zum Abbrechen, Bild-Tokens (angenommen: 1100 je Bild), Abschalten von „Thinking“.

Doku: <https://ai.google.dev/gemini-api/docs/batch-api> (leitet auf aistudio.google.com weiter).

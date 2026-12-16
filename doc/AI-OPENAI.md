# OpenAI

| Variable | Bedeutung |
| --- | --- |
| `OPENAI_API_KEY` | API-Schlüssel (derselbe wie für die Upload-Beschreibung) |
| `OPENAI_ANALYSIS_MODEL` | Standard `gpt-6-luna` |

Files- und Batches-API: JSONL an `/v1/chat/completions`, Bilder als `data:`-URL mit `detail: low`, `store: false`, Fenster 24 h. Eingabe-, Ergebnis- und Fehlerdateien werden nach dem Abholen gelöscht. Fester Host `api.openai.com`, keine Weiterleitungen. Verarbeitung gilt als **global**.

**Vor dem ersten echten Einsatz prüfen:** Bildeingabe und `response_format` für das gewählte Modell, Bild-Tokens (angenommen: 1000 je Bild).

Doku: <https://developers.openai.com/api/docs/guides/batch>

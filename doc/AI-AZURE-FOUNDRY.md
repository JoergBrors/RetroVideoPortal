# Azure AI Foundry

Das Portal legt **keine** Azure-Ressourcen an. Voraussetzung ist ein vorhandenes Batch-Deployment eines bildfähigen Modells.

| Variable | Bedeutung |
| --- | --- |
| `AZURE_AI_ENDPOINT` | `https://<resource>.openai.azure.com/` (auch `.services.ai.azure.com`, `.cognitiveservices.azure.com`; andere Hosts werden abgelehnt) |
| `AZURE_AI_DEPLOYMENT` | Deployment-Name |
| `AZURE_AI_MODEL` | Modellname (für Preiszuordnung) |
| `AZURE_AI_API_KEY` oder `AZURE_AI_USE_ENTRA=true` | Schlüssel bzw. Entra (Scope `https://ai.azure.com/.default`, Identität des Portals) |
| `AZURE_AI_DEPLOYMENT_TYPE` | `GlobalBatch` (Standard) oder `DataZoneBatch` |
| `AZURE_AI_DATA_ZONE` | `EU` |

„Nur EU“ ist nur bei `DataZoneBatch` **und** `EU` zulässig. Diese Angabe ist eine Zusicherung des Betreibers; das Portal kann den Deployment-Typ nicht nachprüfen. Kein automatischer Wechsel auf Global.

Ein Preis ist nicht vorbelegt: im Preiskatalog eintragen, sonst bleibt der Auftrag in `WaitingForBudget`. Welche Modelle in welcher Region als Data-Zone-Batch mit Bildeingabe verfügbar sind, ist vorab zu prüfen.

Doku: <https://learn.microsoft.com/azure/ai-foundry/openai/how-to/batch>

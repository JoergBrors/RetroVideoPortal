# Implementierungsplan v0.2.0 – KI-Videoanalyse

Branch `feature/v0.2.0-ai-analysis`. Kein Push, Tag, Deployment oder kostenpflichtiger Aufruf.

## Architekturentscheidungen
1. **Wiederverwenden:** `IDocumentStore` (Azure Tables, ETag) für Jobs/Budget; `TranscodeJobQueue` + Worker-API für die Bildextraktion (neuer Jobtyp `frames`); `SourceCache` (Lease während der Nutzung); Worker-Registrierung auch für den Apple-Agenten.
2. **Aufteilung:** Der Worker extrahiert Bilder. Anbieteraufrufe macht nur das Portal (API-Schlüssel erreichen keinen Worker).
3. **Unabhängiger Lebenszyklus:** Fehler in `frames` oder KI setzen nie den HLS-Fehlerstatus.
4. **Ablage:** Jobs/Budget in Tables; Bilder und Ergebnisse in privaten Blobcontainern.
5. **Nachträgliche Analyse:** lokaler Range-Proxy im Worker mit hartem Byte-/Anfragelimit; kein stiller Volldownload.
6. **Szenenerkennung:** standardmäßig aus, weil sie einen vollständigen Dekodierdurchlauf braucht (Abweichung von der Vorgabe `sceneDetection: true`).
7. Die bestehende Upload-Beschreibung (`AiDescription`) bleibt unverändert.

## Phasen
| Phase | Stand |
| --- | --- |
| 1 Analyse, Plan | erledigt |
| 2 AI Core | erledigt |
| 3 Frame Extraction | erledigt (ohne Szenenerkennung) |
| 4 Cloudprovider | implementiert; nur Gemini gegen den echten Dienst gelaufen |
| 5 Apple-Agent | Code geschrieben, nicht gebaut |
| 6 Portal-Integration | erledigt |
| 7 Benchmark | Export und eine lokale Messung; kein Anbietervergleich |
| 8 Abnahme, Doku | Doku erledigt, Abnahme mit den genannten Lücken |

## Recherchestand (2026-12-16, offizielle Seiten)
- OpenAI `gpt-6-luna`: Standard 0,10 / 0,50 USD, Batch 0,05 / 0,25 USD je 1 Mio. Tokens. Bild-Token für dieses Modell nicht dokumentiert. Batch: 50 000 Requests, 200 MB.
- Gemini `gemini-3.1-flash-lite`: Standard 0,25 / 1,50, Batch 0,125 / 0,75 USD. JSON-Modus-Felder für `generateContent` und Bild-Token nicht auf den gelesenen Seiten. Inline-Batch < 20 MB.
- Azure: Global Batch und Data Zone Batch, v1-Basis `https://<resource>.openai.azure.com/openai/v1/`, Header `api-key` oder Entra (`https://ai.azure.com/.default`). Keine Preise auf der Seite; gpt-5.x laut Tabelle nicht in europäischen Data-Zone-Regionen.

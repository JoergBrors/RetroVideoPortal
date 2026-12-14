# KI-Beschreibung von Standbildern

Status: umgesetzt, **standardmäßig aus**. Nicht gegen ein echtes Modell getestet (nur Unit-Tests mit Stub und UI-Test mit simulierter API).

## Prinzip
- Der Browser entnimmt Standbilder (`rvp-frames.js`). Nur auf Klick auf „Beschreibung vorschlagen“ gehen höchstens `AiDescription:MaxImages` JPEGs an `POST /api/describe`.
- Das Portal ruft einen **lokalen** Bildmodell-Server im Ollama-Format auf (`POST {Endpoint}/api/generate`, `stream:false`). Es gibt keine externen KI-Dienste: `AiDescription:Endpoint` muss auf einen Host aus `AiDescription:AllowedHosts` zeigen (Standard: `localhost`, `127.0.0.1`, `::1`, `host.docker.internal`, `ollama`). Sonst startet das Portal nicht (bei `Enabled=true`) bzw. die API antwortet mit `AI_DISABLED`.
- Ablauf: je Bild eine kurze deutsche Bildunterschrift, danach eine reine Text-Zusammenfassung zu `Titel:`/`Beschreibung:`. Funktioniert damit auch mit Modellen, die nur ein Bild pro Anfrage verarbeiten. Die Bildunterschriften werden im zweiten Schritt als Daten, nicht als Anweisung behandelt.
- Das Ergebnis ist ein **unverifizierter KI-Vorschlag** (`source: AiSuggestion`, `verified: false`). Die Oberfläche zeigt ihn als Text an und übernimmt ihn erst nach Klick; Titel und Beschreibung bleiben editierbar. Titel höchstens 120, Beschreibung höchstens 2000 Zeichen.
- Das Prompt weist das Modell an, keine Personennamen zu nennen und keine Identitäten zu raten.

## API
| Aufruf | Zweck |
|---|---|
| `GET /api/describe/status` | `{ enabled, model, maxImages, localOnly }` |
| `POST /api/describe` | Body `{ "images": ["<base64-JPEG>", …] }`, 1 bis `MaxImages` Bilder, je ≤ 256 KiB und mit JPEG-Signatur → `{ title, description, model, imageCount, source, verified }` |

Fehler: `400 INVALID_IMAGE`, `503 AI_DISABLED`, `503 AI_BUSY` (mit `Retry-After: 5`, es läuft höchstens eine Beschreibung gleichzeitig), `502 AI_UNAVAILABLE` (Modell nicht erreichbar oder Zeitüberschreitung). Eigene Rate-Limit-Policy `ai-describe` (Standard 6 pro Minute und Benutzer); das globale Limit bleibt aktiv. Es gelten Uploader-Rolle und CSRF wie bei den übrigen Uploader-APIs.

## Datenschutz
- Bilder werden weder gespeichert noch geloggt; im Log stehen nur Anzahl, Modellname und Dauer.
- Der HTTP-Client nutzt keinen Proxy und folgt keinen Weiterleitungen.

## Einrichten (nicht automatisiert, keine Installation durch das Repo)
1. Lokalen Ollama-Server betreiben und ein Bildmodell laden (z. B. `moondream`; Qualität und Ressourcenbedarf sind nicht gemessen).
2. `AiDescription:Enabled=true`, bei Bedarf `Endpoint`/`Model` setzen (Docker: `AI_DESCRIPTION_ENABLED`, `AI_DESCRIPTION_ENDPOINT`, `AI_DESCRIPTION_MODEL`). Aus dem Container ist der Host unter Linux ggf. nur mit `extra_hosts: host.docker.internal:host-gateway` erreichbar.

## Grenzen
- Qualität und Dauer hängen vom Modell ab (Hypothese: kleine Modelle beschreiben grob und können Details erfinden). Es gibt keine Messwerte.
- Pro Beschreibung entstehen N+1 Modellaufrufe.

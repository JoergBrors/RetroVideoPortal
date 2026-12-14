# KI-Beschreibung von Standbildern

Status: umgesetzt, **standardmäßig aus**. Nicht gegen ein echtes Modell getestet (nur Unit-Tests mit Stub und UI-Test mit simulierter API).

## Anbieter OpenAI (Entscheidung 2026-12-14)

`AiDescription:Provider=OpenAI` überträgt die Standbilder an `https://api.openai.com/v1/chat/completions`. Damit gilt die folgende Aussage „keine externen KI-Dienste“ nur noch für den Anbieter `Ollama`.

- Aktiv erst mit `Enabled=true` **und** Schlüssel (`OPENAI_API_KEY` in `.env` bzw. `AiDescription__ApiKey`; nie ins Repo).
- Die Oberfläche fragt vor jedem Versand um Zustimmung; die API lehnt ohne `externalConsent: true` mit `AI_CONSENT_REQUIRED` ab. Versendet werden nur Standbilder, keine Videos, Dateinamen oder Benutzerdaten.
- Modell `gpt-5.6-luna`, `detail: low`, `store: false`. `store: false` ist keine Zusage, dass OpenAI nichts vorübergehend speichert; die Datenverarbeitungsbedingungen des Kontos sind selbst zu prüfen.
- Kostengrenze `MaxCostPerImageEur=0.002`. Ungünstigster Fall (ein Bild, volle Ausgabe): 1.108 Eingabe- und 600 Ausgabe-Token ≈ 0,00094 € (rechnerisch, nicht gemessen; Preise 0,20 / 1,20 USD je 1 Mio. Token, Stand 2026-12-14, 1 USD vorsichtig als 1 EUR). Überschreitet die Konfiguration die Grenze, startet das Portal bei aktivierter KI nicht. Bei Modellwechsel Preise mit anpassen. Zur Laufzeit wird der Verbrauch geloggt (`Ai.ProviderUsage`).
- Die Grenze begrenzt Kosten je Bild, nicht das Monatsbudget. Dafür ein Ausgabenlimit im OpenAI-Konto setzen.

## Batch-Verarbeitung (OpenAI Batch API)

Der bevorzugte, günstige Weg: halber Preis (`gpt-5.6-luna`: 0,10 / 0,60 USD je 1 Mio. Token laut Preisseite, Stand 2026-12-14), Ergebnis innerhalb von 24 Stunden.

1. Auf der Upload-Seite wird der Haken „per OpenAI-Batch beschreiben“ gesetzt (zugleich Einwilligung). Nach dem Upload geht je Video **ein** Auftrag mit allen Standbildern an `POST /api/describe/batch/{videoId}` (nur Besitzer, CSRF, Policy `ai-describe`).
2. Alle `BatchIntervalMinutes` (Standard 10) reicht das Portal bis zu `BatchMaxRequests` wartende Aufträge gemeinsam ein (JSONL mit `purpose=batch`, Endpoint `/v1/chat/completions`, `completion_window=24h`) und holt fertige Ergebnisse ab.
3. Die Videobibliothek zeigt Status und Vorschlag; erst „Als Beschreibung übernehmen“ schreibt ihn ins Video.

- Zustände: `Queued`, `Submitting`, `Submitted`, `Completed`, `Failed`. Ist eine Einreichung unklar (Abbruch, Zeitüberschreitung, 5xx beim Anlegen), wird **nicht** automatisch wiederholt, um Doppelkosten zu vermeiden.
- Zwischenspeicher: `<DataDirectory>/ai-batch/<videoId>.json`. Die Bilder stehen dort nur bis zur Einreichung. Nach Abschluss löscht das Portal Ein-, Ausgabe- und Fehlerdatei bei OpenAI; als Rückfall verfallen sie nach 7 Tagen.
- Löschen eines Videos entfernt seinen Auftrag. Ein bereits eingereichter Auftrag wird trotzdem berechnet.
- Voraussetzung: eine Portalinstanz (Zustand liegt in Dateien).
- Nicht gegen die echte API getestet. Die OpenAI-Doku bestätigt Base64-Bilder im Batch nicht ausdrücklich; vor breiter Nutzung mit einem Video prüfen.
- Bestandsvideos: derzeit nur beim Upload anforderbar (die Standbilder entstehen im Browser).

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

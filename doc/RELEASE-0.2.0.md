# Release 0.2.0 (nicht veröffentlicht)

Neu: optionale [KI-Videoanalyse](AI-VIDEO-ANALYSIS.md) mit mehreren Anbietern, Budget, Datenschutzprofilen und Apple-Agent (ungetestet). Portal 0.2.0, Worker/Tray 1.2.0.

## Umstieg
1. Daten wie gewohnt sichern.
2. `docker compose up -d --build`. Neue Tabellen (`VideoAnalysisJobs`, `VideoAiStates`, `AiBudget`) und der Container `ai-analysis` kommen hinzu; bestehende Daten bleiben unverändert.
3. Externe Worker-Agenten neu veröffentlichen und installieren ([Worker](worker.md)).
4. Die Analyse bleibt aus, bis ein Admin sie einschaltet.

## Zurück auf den vorherigen Stand
1. Analyse ausschalten und offene Analysen abbrechen.
2. Vorherigen Stand bauen und starten. Zusätzliche Tabellen und Blobs werden ignoriert und können bleiben.

## Nicht geprüft
OpenAI- und Azure-Aufrufe (Gemini lief), Apple-Agent, echtes Azure Storage, Lasttests, große und HDR-Videos.

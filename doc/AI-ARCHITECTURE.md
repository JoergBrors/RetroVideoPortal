# Architektur der KI-Analyse

```mermaid
flowchart LR
  B[Browser] --> P[Portal: AiAnalysisService]
  P -->|Auftrag 'frames'| Q[(Auftragswarteschlange)]
  W[Worker] -->|holt| Q
  W -->|Range oder Cache| S[(private Videoblobs)]
  W -->|JPEG + manifest.json| O[(Ausgabeblobs)]
  P -->|liest Bilder| O
  P -->|Batch| C[Gemini / OpenAI / Azure]
  A[macOS-Agent] -->|holt Stapel, liefert Text| P
  P --> T[(Tables: Jobs, Freigaben, Budget)]
  P --> R[(Container ai-analysis: Ergebnisse, Teilergebnisse, Agent-Warteschlange)]
```

| Baustein | Ort |
| --- | --- |
| Datenmodell, Datenschutzregel, Bildanzahl | `Core/VideoAnalysis.cs` |
| Ablauf, Budget, Anbieter, Prüfung | `Infrastructure/Ai/Analysis/` |
| Extraktion, Range-Proxy | `Transcoder/FrameExtraction.cs`, `RangeProxy.cs` |
| Oberfläche, Agent-API | `Web/Pages/{Videos,Admin}/Ai`, `Web/VideoAnalysisWeb.cs` |

Je Batch führt der Dienst ein JSON-Protokoll im Container `ai-analysis` (`AiAnalysisService.Batches.cs`); es trägt Wiederanlauf und Batch-Monitor.

Ein Hintergrunddienst prüft alle 10 Sekunden. Zustandswechsel laufen über ETags; eigene Lease-Felder je KI-Auftrag gibt es nicht. Ausgelegt ist der Dienst für **eine** Portalinstanz.

`IVideoAiProvider` kapselt nur den Transport (Senden, Status, Abbrechen, Aufräumen, Fähigkeiten, Verbindungstest). Kostenschätzung, Prompts und Ergebnisprüfung liegen anbieterunabhängig im Dienst.

Fehler der Analyse berühren weder Upload noch Konvertierung oder Wiedergabe. Die ältere Upload-Beschreibung (`AiDescription`) ist davon unabhängig und unverändert.

Entscheidungen: [ADRs](adr/Multi-Provider-AI-Architecture.md).

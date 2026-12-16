# Fehlersuche

| Symptom | Prüfen |
| --- | --- |
| Bleibt in `ExtractingFrames` | Läuft ein Worker ab 1.2.0 (*Videokonvertierung → Worker*)? Alte Agenten nehmen keine Bildaufträge an. |
| `WaitingForProvider` | Aktiviert, Schlüssel gesetzt, Cloud erlaubt, Datenschutzprofil, Strategie |
| `WaitingForBudget` | Preiskatalog und Monatsbudget |
| „Leselimit überschritten“ | Limit erhöhen oder Volldownload erlauben |
| `SubmissionUncertain` | Beim Anbieter nachsehen, ob der Stapel existiert, erst dann erneut senden |
| `ReviewRequired` | Antwort ungültig. Wurde sie abgeschnitten, „Ausgabe-Tokens“ erhöhen (Standard 4000), dann „Erneut analysieren“; sonst Modell prüfen |
| Apple nicht verfügbar | `diagnose.sh` auf dem Mac |

Logzeilen beginnen mit `AiAnalysis.`; sie enthalten keine Inhalte. Eine unlesbare `ai-analysis.json` schaltet die Analyse ab, ein unlesbarer Preiskatalog macht alle Preise unbekannt.

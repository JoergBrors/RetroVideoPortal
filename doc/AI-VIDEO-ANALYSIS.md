# KI-Videoanalyse (v0.2.0)

Optional und im Auslieferungszustand **aus**. Ohne Anbieter funktioniert das Portal wie bisher.
Analysiert werden ausgewählte Einzelbilder mit Zeitstempeln – nie das Video, der Ton oder der Dateiname.

## Einrichten
1. Anbieter konfigurieren ([Anbieter](AI-PROVIDERS.md)) und Portal neu starten.
2. Als Admin *KI-Videoanalyse* öffnen: aktivieren, Anbieter auswählen, Budget setzen; für Cloudanbieter zusätzlich Cloudverarbeitung erlauben.
3. In *Videos* beim eigenen Video *KI-Analyse* öffnen, Datenschutzprofil wählen und starten.

Ein Transcoder-Worker ab Agent 1.2.0 muss laufen; er extrahiert die Bilder.

![Administration](hilfe/bilder/21-ki-administration.png)
![Ergebnis (Mock-Anbieter)](hilfe/bilder/22-ki-ergebnis.png)

## Ergebnis übernehmen
Ergebnisse sind **nicht verifizierte Vorschläge**. Beschreibung, Kurzbeschreibung und Schlagwörter werden nur nach Häkchen und Klick übernommen. Nichts wird veröffentlicht.

## Zustände
`Pending → ExtractingFrames → FramesReady → Submitting → BatchSubmitted | LocalProcessing → Completed`

| Zustand | Bedeutung / Handlung |
| --- | --- |
| WaitingForProvider | kein zulässiger Anbieter; Freigaben und Konfiguration prüfen |
| WaitingForBudget | Monatsbudget ausgeschöpft oder Preis unbekannt |
| BudgetExceeded | Prognose über dem Limit je Video |
| RetryScheduled | Anbieter hat nicht angenommen (z. B. 429); wird wiederholt |
| SubmissionUncertain | unklar, ob angenommen; nur der Admin sendet erneut (mögliche Doppelkosten) |
| ReviewRequired | Antwort war ungültig und wurde verworfen |
| Failed, Cancelled, Expired | Ende; Grund steht am Auftrag |

## Grenzen
- Szenenerkennung ist nicht implementiert; die Bilder werden gleichmäßig über die Laufzeit verteilt.
- Kein Tonspur-Verständnis, keine Gesichtserkennung.
- Freigegebene Kurzbeschreibung und Schlagwörter werden gespeichert, aber noch nirgends durchsucht oder angezeigt außer auf der Analyseseite.

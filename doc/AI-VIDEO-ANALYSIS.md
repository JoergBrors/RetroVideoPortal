# KI-Videoanalyse (v0.2.0)

Optional und im Auslieferungszustand **aus**. Ohne Anbieter funktioniert das Portal wie bisher.
Analysiert werden ausgewählte Einzelbilder mit Zeitstempeln – nie das Video, der Ton oder der Dateiname.

## Einrichten
1. Als Admin *KI-Videoanalyse → Modelle und Schlüssel*: Modell und API-Schlüssel eintragen ([Anbieter](AI-PROVIDERS.md)); gilt ohne Neustart.
2. Darunter unter *Einstellungen*: aktivieren, Anbieter auswählen, Budget setzen, „Ausgabe-Tokens“ mindestens 4000; für Cloudanbieter zusätzlich **„Cloud-Verarbeitung erlauben“**.
3. In *Videos* beim eigenen Video *KI-Analyse* öffnen, Datenschutzprofil wählen und starten.

Ein Transcoder-Worker ab Agent 1.2.0 muss laufen; er extrahiert die Bilder.

![Administration](hilfe/bilder/21-ki-administration.png)
![Ergebnis (Mock-Anbieter)](hilfe/bilder/22-ki-ergebnis.png)

## Verfolgen
- **Analyseseite:** zeigt Schritt 1 (Bilder erzeugen bzw. Warteschlange), 2 (sammeln und senden) und 3 (beim Anbieter) und aktualisiert sich alle 10 Sekunden. Die Bildextraktion kommt vor wartenden Konvertierungen; ein laufender Auftrag wird nicht unterbrochen.
- **Adminseite, „Aufträge, Historie und Vergleich“:** Videotitel, „Analyse öffnen“ (nur eigene Videos) und Ergebnis-JSON.
- **Batch-Monitor:** wartende Aufträge, Inhalt jedes Batches, JSON-Downloads und **Jetzt senden** ([Bündelung](AI-BATCH-PROCESSING.md)).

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

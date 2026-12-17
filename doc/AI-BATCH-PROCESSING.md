# Bündelung und Wiederholung

- Cloudaufträge werden bis zu 300 s gesammelt, höchstens 20 Videos je Stapel, 2 Stapel gleichzeitig. Lokale Anbieter starten sofort.
- Passen die Bilder eines Videos nicht in eine Anfrage, folgen Gruppenanfragen und danach eine Zusammenfassung (zweiter Stapel).
- Vor dem Senden wird der Zustand `Submitting` gespeichert. Bricht der Vorgang unklar ab (Netzfehler, 5xx, Neustart), wird **nicht** automatisch wiederholt (`SubmissionUncertain`).
- 429 und klare Ablehnungen: nichts angelegt. 429 wird mit wachsendem Abstand, mindestens `Retry-After`, bis zu 3-mal wiederholt.
- Abfragen: ab 60 s, mit dem Alter des Auftrags bis 15 Minuten. Höchstalter 48 h.
- Fehlende Teilantworten werden im Ergebnis als Einschränkung vermerkt.
- Abschalten stoppt neue Übermittlungen; bereits gesendete Stapel werden noch abgeholt.

## Protokoll, Wiederanlauf, Monitor
Je Batch liegt im Container `ai-analysis` ein Protokoll `batches/<Zeit-ID>.json` (Aufträge, Anfrage-IDs, Anbieter-ID), geschrieben **vor** dem Senden. Abgeholte Antworten werden in `batch-results/` gesichert, bevor sie einsortiert werden; die geprüften Ergebnisse liegen je Auftrag unter `results/<JobId>.json`. Nach einem Neustart werden Aufträge über das Protokoll wieder angehängt. Fehlt die Anbieter-ID (`Uncertain`), kann der Admin die beim Anbieter nachgesehene ID zuordnen, ohne erneut zu senden.

**Jetzt beim Anbieter abfragen** (Analyseseite und Monitor) zieht die nächste Statusabfrage vor, höchstens alle 10 Sekunden.

Mit **Jetzt senden** überspringt der Admin dort die Sammelzeit für bereitliegende Aufträge.

Der **Batch-Monitor** (*KI-Videoanalyse → Batch-Monitor*) zeigt wartende Aufträge, die Aufträge je Batch und bietet Batch- und Ergebnis-JSON zum Download. Protokolle bleiben dauerhaft; beim Verwerfen eines Auftrags oder Löschen eines Videos werden dessen Antworten entfernt. Ein Batch wird bei etwa 100 MB Bilddaten geteilt. Vor dieser Funktion gesendete Aufträge haben kein Protokoll und werden wie bisher abgeholt.

Derselbe Auftrag (Video, Anbieter, Modell, Profil, Sprache, Versionen) wird nur einmal angelegt; eine Neuanalyse muss ausdrücklich gewählt werden.

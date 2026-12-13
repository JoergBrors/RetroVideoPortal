# ADR-009: Priorität von Analyseaggregaten

- Status: angenommen.
- Ausgangslage: Einzelereignisbudget konnte HTTP und Zeitreihen entfernen.
- Entscheidung: Zusammenfassung, Verbindungen, HTTP-Status, Durchsatz und TCP-Fensteraggregate bleiben P0/P1. P2/P3 Details werden zuerst begrenzt; Zeitreihen werden mit erhaltenen Volumensummen gröber.
- Alternativen: Ereignisse gleich behandeln; Aggregate verwerfen, wenn Tokenbudget knapp ist.
- Begründung: Nutzerfragen nach Transfer-/HTTP-Verhalten benötigen Zeitreihen und Statussummen.
- Konsequenzen: Wenn Pflichtmetadaten selbst das Limit überschreiten, wird ein Fehler ausgegeben. Manifest hält Kürzungen und Tokenheuristik fest.
- Einschränkungen: Tokenheuristik ist keine Modelltokenzählung; Capturefilter begrenzen die Aussage.
- Test: synthetischer Budgetexport und Sicherstellung der Pflichtdateien.

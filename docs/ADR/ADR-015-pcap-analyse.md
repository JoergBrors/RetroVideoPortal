# ADR-015: Budgetpriorität, TCP-Fenster und Streamklassifizierung

- Status: angenommen.
- Ausgangslage: Niedriges Exportbudget entfernte HTTP-Details und Durchsatzzeitreihe; Rückrichtung konnte unbekannt bleiben.
- Entscheidung: HTTP-/Durchsatz-/TCP-Fensteraggregate sind P0/P1 und profilunabhängig; Details werden repräsentativ gekürzt und manifestiert. Klassifizierung gilt bidirektional für Stream; DNS/TLS/HTTP-Namen und konfigurierter Port haben ausgewiesene Evidenz. Zero-Window-Phasen werden dedupliziert.
- Alternativen: Events allein exportieren; Port als eindeutigen Dienstbeweis werten; Zero Window ursächlich als Datenträgerproblem deuten.
- Begründung: Aggregate überleben Kürzung; Evidenzniveau und Ursache bleiben transparent.
- Konsequenzen: Große Basisstatistiken können selbst ein sehr kleines Budget überschreiten; dann folgt eine verständliche Fehlermeldung. Zeitreihenauflösung kann adaptiv sinken.
- Einschränkungen: TShark-Marker und Capture-Offloading beeinflussen Daten; verschlüsseltes HTTP bleibt unbekannt; Phasen ohne positives Update sind unvollständig.
- Test: synthetische TCP-Fenster, Rückrichtung, HTTP-Redaktion, Tokenbudget und Vergleichsartefakte.

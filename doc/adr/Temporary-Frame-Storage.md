# ADR: Temporäre Einzelbilder

**Status:** umgesetzt

**Entscheidung:** Bilder liegen privat in der Ausgabe ihres Extraktionsauftrags und werden nach Abschluss gelöscht. Gelesen wird aus Cache oder per begrenztem Range-Zugriff; Volldownload nur nach Freigabe. Szenenerkennung entfällt, weil sie das ganze Video dekodieren müsste (Abweichung vom Auftrag).

**Folgen:** Neuanalysen extrahieren erneut. Kein periodischer Aufräumlauf für Reste nach fehlgeschlagenem Löschen.

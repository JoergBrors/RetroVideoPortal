# Architektur

PowerShell ist der einzige unterstützte Bedienungseinstieg. `Run.ps1` ruft den Interpreter in `.venv` mit Argument-Array und ohne Shell-Verkettung auf. Python validiert Aufnahme und Parameter, findet TShark, prüft Feldbestand und Displayfilter und startet TShark ohne Shell.

TShark liefert pro Paket nur Felder aus `SAFE_FIELDS`; Python liest TSV zeilenweise. Fluss- und Durchsatzsummen liegen temporär in SQLite. Begrenzte DNS-, TLS-, HTTP- und Fehlerereignisse sowie Paketdetails werden pseudonymisiert und in Exportdateien geschrieben. Vor optionalem ZIP folgt ein Sensitivitätsscan.

HTTP-URI und Host werden nur für lokale Klassifikation im Speicher angefordert, niemals exportiert. Klassifizierte TCP-Streams übernehmen dieselbe Serviceklasse in Gegenrichtung. Zero-Window-Phasen sind pro Richtung und Stream dedupliziert; eine nicht abgeschlossene Phase ist als unvollständig markiert. Empfangsfenster sind kein Ursachenbeweis.

P0-Aggregate bleiben unabhängig vom Detailbudget erhalten. Zeitreihen können bei Budgetüberschreitung gröber aggregiert werden; Ereignisdetails erhalten eine Kürzungszahl im Manifest. Der Vergleich liest vorhandene Analyseordner oder analysiert mehrere Mitschnitte temporär. Das Python-Paket hat keine Runtime-Abhängigkeiten.

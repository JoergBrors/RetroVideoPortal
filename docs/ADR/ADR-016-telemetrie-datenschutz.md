# ADR-016: Datensparsame Fortschritts- und Playbacktelemetrie

- Status: angenommen.
- Ausgangslage: Clientfortschritt, Storagezustand und tatsächliche Videowiedergabe sind verschiedene Beobachtungen.
- Entscheidung: Fortschritt wird als begrenzter `ClientReported` Wert gedrosselt gespeichert. Serverabfrage des Blobs ist maßgeblich für `COMPLETED`. Playback speichert Ereigniszustand und gepufferte Bereiche, aber keine SAS-URL oder Tracking-Pixel.
- Alternativen: Clientbytes verifizieren nennen; jeden Uploadblock als Tabellenzeile speichern; Wiedergabeende als Kenntnisnahme werten.
- Begründung: Verhindert übertriebene Aussagen und reduziert Telemetrievolumen.
- Konsequenzen: Status ist kompakt, regelmäßige CAS-Updates können im Konflikt zusammengeführt werden.
- Einschränkungen: Browser kann Bytes fälschlich melden; Wiedergabeende belegt keine Aufmerksamkeit. Kenntnisnahme verlangt separaten Klick.
- Test: Größenbegrenzung, Intervall, Autorisierung, Seek/Pause und expliziter Bestätigungspfad.

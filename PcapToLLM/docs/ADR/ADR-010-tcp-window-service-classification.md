# ADR-010: TCP-Empfangsfenster und Streamdienst

- Status: angenommen.
- Ausgangslage: Zero-Window-Marker konnten wiederholt sein; Dienstlabel fehlte teils in der Gegenrichtung.
- Entscheidung: Empfangsfenster werden pro gerichteter Verbindung phasenweise dedupliziert. Positive Window-Updates beenden sichtbare Phasen; offene Phasen sind unvollständig. Dienstklasse wird streamweit in beide Richtungen geteilt und mit Host-/DNS-/TLS-/Portevidenz versehen.
- Alternativen: Zählung jedes Flags als separate Störung; Quellport allein als Dienst.
- Begründung: Phasen zeigen beobachtete Dauer und Gegenrichtung, ohne Ursache zu behaupten.
- Konsequenzen: Duration-Vorher/Nachher-Payload ist durch Zeitbucketgrenzen eine Schätzung.
- Einschränkungen: TShark-Marker, Captureverlust und Offloading beeinflussen Signale; Portkonfiguration ist Heuristik. Keine Ursache wie Storage oder CPU wird aus Window geschlossen.
- Test: synthetische TCP-Phasen, Wiederholungssignale und bidirektionale Azurite-Klassifizierung.

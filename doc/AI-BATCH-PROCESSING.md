# Bündelung und Wiederholung

- Cloudaufträge werden bis zu 300 s gesammelt, höchstens 20 Videos je Stapel, 2 Stapel gleichzeitig. Lokale Anbieter starten sofort.
- Passen die Bilder eines Videos nicht in eine Anfrage, folgen Gruppenanfragen und danach eine Zusammenfassung (zweiter Stapel).
- Vor dem Senden wird der Zustand `Submitting` gespeichert. Bricht der Vorgang unklar ab (Netzfehler, 5xx, Neustart), wird **nicht** automatisch wiederholt (`SubmissionUncertain`).
- 429 und klare Ablehnungen: nichts angelegt. 429 wird mit wachsendem Abstand, mindestens `Retry-After`, bis zu 3-mal wiederholt.
- Abfragen: ab 60 s, mit dem Alter des Auftrags bis 15 Minuten. Höchstalter 48 h.
- Fehlende Teilantworten werden im Ergebnis als Einschränkung vermerkt.
- Abschalten stoppt neue Übermittlungen; bereits gesendete Stapel werden noch abgeholt.

Derselbe Auftrag (Video, Anbieter, Modell, Profil, Sprache, Versionen) wird nur einmal angelegt; eine Neuanalyse muss ausdrücklich gewählt werden.

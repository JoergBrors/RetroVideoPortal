# Messwerte

Die Adminseite exportiert je Analyse (CSV/JSON): Bilder, Bytes, Range-Anfragen, Laufzeiten, Tokens, Kosten, Gültigkeit und eine manuelle Bewertung 0–5.

## Gemessen (2026-12-16, lokaler Docker-Stack, Azurite, synthetisches Video 12 s / 4,6 MiB, Mock-Anbieter)
| Weg | Bilder | gelesen | Anfragen | Extraktion |
| --- | --- | --- | --- | --- |
| Range | 8 | 4 813 041 Bytes (ganze Datei) | 10 | 5–6 s |
| Worker-Cache | 1* | 0 | 0 | 2,8 s |

\* Lauf vor der Korrektur der Duplikaterkennung, nicht vergleichbar.

Bei dieser kleinen Datei spart der Range-Weg **nichts**. Ersparnisse bei großen Dateien sind eine ungemessene Erwartung. CPU-Zeit wird im Linux-Container als 0 gemeldet (bekannter Fehler der Messung).

## Gemini, ein Video (2026-12-16, `gemini-3.1-flash-lite`, Batch)
35 Bilder, 41 785 Eingabe- und 3 408 Ausgabe-Tokens, berechnet rund 0,0078 USD (Katalogpreis, keine Abrechnung), rund 15 Minuten vom Start bis zum Ergebnis. Ein Einzelfall, keine belastbare Kennzahl.

Qualität wurde nicht bewertet; andere Anbieter wurden **nicht** gemessen. Vergleich: dieselben Videos mit „erneut analysieren“ je Anbieter laufen lassen, bewerten, exportieren.

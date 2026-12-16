# Messwerte

Die Adminseite exportiert je Analyse (CSV/JSON): Bilder, Bytes, Range-Anfragen, Laufzeiten, Tokens, Kosten, Gültigkeit und eine manuelle Bewertung 0–5.

## Gemessen (2026-12-16, lokaler Docker-Stack, Azurite, synthetisches Video 12 s / 4,6 MiB, Mock-Anbieter)
| Weg | Bilder | gelesen | Anfragen | Extraktion |
| --- | --- | --- | --- | --- |
| Range | 8 | 4 813 041 Bytes (ganze Datei) | 10 | 5–6 s |
| Worker-Cache | 1* | 0 | 0 | 2,8 s |

\* Lauf vor der Korrektur der Duplikaterkennung, nicht vergleichbar.

Bei dieser kleinen Datei spart der Range-Weg **nichts**. Ersparnisse bei großen Dateien sind eine ungemessene Erwartung. CPU-Zeit wird im Linux-Container als 0 gemeldet (bekannter Fehler der Messung).

Qualität, Kosten und Laufzeit echter Anbieter wurden **nicht** gemessen. Vergleich: dieselben Videos mit „erneut analysieren“ je Anbieter laufen lassen, bewerten, exportieren.

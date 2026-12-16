# Bildextraktion

| Dauer | Economy | Standard | Detailed |
| --- | --- | --- | --- |
| ≤ 30 s | 4 | 8 | 15 |
| 1 min | 6 | 12 | 30 |
| 5 min | 15 | 30 | 60 |
| 10 min | 20 | 40 | 90 |
| 30 min | 40 | 80 | 180 |
| 60 min | 60 | 120 | 240 |
| 90 min | 90 | 180 | 360 |
| ≥ 120 min | 120 | 240 | 480 |

Dazwischen linear; Obergrenze „maximale Bildanzahl“. JPEG, längste Seite 640 px, Qualität 75, Seitenverhältnis und Rotation erhalten. Schwarze Bilder und nahezu gleiche Folgebilder werden verworfen. HDR wird ohne Tonemapping extrahiert und im Ergebnis vermerkt.

## Quelle lesen
1. Liegt das Video im Worker-Cache: von dort.
2. Volldownload nur, wenn der Admin ihn erlaubt hat.
3. Sonst gezielt per HTTP-Range über einen Adapter auf `127.0.0.1`, mit hartem Limit (Standard 512 MB, 4000 Anfragen). Wird es erreicht, schlägt der Auftrag fehl.

Gelesen wird blockweise (512 KiB); bei kleinen Dateien wird so praktisch alles gelesen ([Messung](AI-BENCHMARKS.md)).

Bilder sind Arbeitsdaten und werden nach Abschluss, Abbruch oder Videolöschung gelöscht.

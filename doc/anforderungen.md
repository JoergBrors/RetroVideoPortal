# Projektanforderungen — Zielversion 0.1
Stand 0.0.1 · vereinbarter Umfang, noch nicht implementiert.

## Rollen und Funktionen
- Admin: lokale Benutzer, Rollen und Einstellungen verwalten. Uploader: ausschließlich eigene Videos und Freigaben verwalten. Empfänger: kein Konto.
- Fertige MP4 hochladen; unveränderliche Version pro Upload. Freigabe mit Video, Empfängeradresse, Ablaufzeit und Modus Nur Zustellung / Kenntnisnahme erforderlich.
- Link plus persönlicher Einmalcode aus dem Postfach; nach Prüfung kurz gültiger Abspielzugriff. Kein öffentliches Blob.
- Mailstatus: Versendet = vom Versanddienst angenommen; Zugestellt = bestätigte Annahme durch Empfänger-Mailserver. Ohne Ereignis bleibt Versendet. Keine Lesebestätigung.
- Kenntnisnahme: nur ausdrücklicher Klick, unabhängig vom Mailstatus. Empfängeradresse, Freigabe-ID, unveränderliche Videoversion, UTC-Zeitpunkt speichern. Kein Identitäts- oder Wiedergabenachweis.
- Falsche, abgelaufene, widerrufene Freigaben sperren. Codes mit geheimem Prüfwert, Ablauf und Versuchslimit. Kein Klartextcode oder Secret in Logs/Git.
## Betrieb
ASP.NET Core Identity + SQLite; Docker Compose mit Portal und Azurite, persistente Volumes. Private Azure Blobs für MP4, Tables für Freigaben, Prüfwerte und Bestätigungen. Keine Portalpasswörter in Tables. Azure-Pilot: App Service F1, echte Blobs/Tables, SQLite erst nach Persistenztest, separate Kostenprüfung. Testmailadapter lokal, echter Anbieter mit Zustellereignissen später; Upload/Versand nur freigeschaltete Tester.
## Nicht im Umfang
Keine Tracking-Pixel, Konvertierung, öffentliche Bibliothek, Mandantenfähigkeit oder MySQL. Lizenz und Mailanbieter offen. Kein Deployment, Veröffentlichung oder realer Versand ohne Auftrag.
## Version 0.0.1
Nur interaktiver UI-Entwurf mit synthetischen Daten. Keine echte Authentifizierung, Speicherung von Videos, Backend oder Sicherheitsgarantie. Erst nach Freigabe der ADRs und GUI beginnt die Implementierung.
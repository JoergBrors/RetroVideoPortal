# Arbeitspakete und Abnahme
## Priorität
P0: Klickdummy und ADRs prüfen, Freigabe einholen. P1: ASP.NET-Core-Grundgerüst, Identity/Rollen, Compose, Persistenz. P2: private MP4-Versionen, Besitzprüfung, Share/Code/Proxy. P3: Testmailadapter, Zustellereignisse, explizite Bestätigung, getrennte Übersicht. P4: negative Tests, Neustart/Backup, Secret- und Logprüfung, README/.env.example. P5: optional Azure-Pilot nur auf Auftrag, Anbieter/Lizenz entscheiden.
## Manueller Dummy-Test
1. Admin → Uploader anlegen.
2. Uploader → MP4 auswählen oder Demo-Video anlegen. Dieselbe Version an zwei .test-Adressen teilen, je ein Modus.
3. Testpostfach → Zustellung für beide simulieren. Empfängerlink öffnen, falschen Code prüfen, richtigen Code verwenden.
4. Bei Nur Zustellung kein Bestätigungsbutton; bei Kenntnisnahme erst nach ausdrücklichem Klick Bestätigt. Übersicht getrennt prüfen.
5. Weitere Freigaben widerrufen oder im Testpostfach ablaufen lassen; Zugriff muss scheitern. Browser neu laden und simulierten Zustand prüfen (bei verfügbarem localStorage).
## Echte Abnahme (nach Implementierung)
Integration/E2E: Identity-Rollen, Fremdzugriff verweigert, MP4-Validierung und unveränderliche Version, kein öffentlicher Blob, falscher/abgelaufener/verbrauchter Code, Versuchslimit, abgelaufener/widerrufener Link auch nach Login, idempotente Bestätigung, verifizierter/deduplizierter Webhook, Statusachsen unabhängig, Neustart mit erhaltenen SQLite/Azurite-Daten, keine Secrets/PII unnötig in Logs. Azure F1 separat testen. Dummy-Tests ersetzen keine Sicherheits- oder Persistenztests.
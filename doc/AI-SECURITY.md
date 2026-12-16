# Sicherheit

- Schlüssel nur in der Portalkonfiguration; nicht in Oberfläche, Logs oder Aufträgen. Fehlertexte der Anbieter werden nicht übernommen.
- Feste bzw. auf Azure-Domains beschränkte Ziele, keine Weiterleitungen.
- Bildinhalt und Modellantwort sind **nicht vertrauenswürdige Daten**: Prompt verbietet das Befolgen von Anweisungen aus Bildern, Modelle erhalten keine Tools, Antworten werden auf Größe und Schema geprüft, HTML und Steuerzeichen entfernt, Ausgabe wird HTML-kodiert. Falsche oder manipulierte Beschreibungen bleiben möglich – darum keine automatische Übernahme.
- Benutzer sehen nur Analysen eigener Videos; Adminseite nur für Admins.
- Worker lesen die Quelle mit auftragsbezogener SAS; der Range-Adapter lauscht nur auf Loopback mit zufälligem Pfad.
- Agent-API: Worker-Schlüssel, Rate-Limit, HTTPS außer im lokalen Entwicklungsbetrieb.
- CSV-Export ist gegen Formelinjektion geschützt.

Restrisiken: Admin-Zugriff reicht für Aktivierung und Budgeterhöhung. Benutzer können für eigene Videos das Profil lockern, sobald der Admin Cloud erlaubt; die Kosten begrenzt nur das Budget. Scheitert das Löschen von Bildern, gibt es keinen periodischen Nachlauf.

# Fehlerbehebung

- HTTP- oder Azureoperationen fehlen: Prüfe `http_summary.json` auf `unknown_due_to_tls_encryption`. Verschlüsselter HTTP-Inhalt wird nicht abgeleitet.
- TCP Zero Window: `tcp_windows.json` trennt gezählte Signale und deduplizierte Phasen. Unvollständige Phasen enden am Capture-Rand; Ursache aus Mitschnittmetadaten allein nicht bestimmbar.
- Vergleich zeigt `unbekannt`: Der jeweilige Export war älter oder Profil-/Capturefilter hat den Messwert nicht erzeugt. Null ist fehlende Beobachtung, nicht null Traffic.
- `Pflichtinformationen überschreiten das Exportlimit`: `-MaxTokens`/`-MaxSizeMB` erhöhen. Pflichtaggregate werden nicht stillschweigend entfernt.

| Meldung / Problem | Abhilfe |
|---|---|
| Python fehlt oder zu alt | Python 3.11+ installieren, erneut `Setup.ps1` ausführen |
| TShark fehlt | Wireshark installieren oder `TSHARK_PATH` auf `tshark.exe` setzen |
| TShark-Feldprüfung scheitert | Wireshark aktualisieren; fehlende Felder stehen im Manifest, Pflichtfelder benötigen aktuelle Version |
| Displayfilter ungültig | Filter in Wireshark prüfen und Anführungszeichen in PowerShell setzen |
| Aufnahme leer/beschädigt | Mit Wireshark öffnen; prüfen, ob der Mitschnitt eine PCAP- oder PCAPNG-Datei ist |
| Kein HTTP bei HTTPS | Erwartbares Verhalten: ohne Schlüsseldatei/Entschlüsselung sind Anwendungsheader verschlüsselt |
| Exportbudget zu klein | `-MaxTokens` oder `-MaxSizeMB` erhöhen; Pflichtmetadaten werden nicht entfernt |
| Zielordner existiert schon | Einen leeren/neuen `-Output`-Pfad verwenden |
| TShark wird unterbrochen | STRG+C beendet den Unterprozess; Teilergebnisse werden nicht als vollständiger Export gemeldet |

Für Diagnose `.\Run.ps1 -Input ... -Verbose` in PowerShell starten. TShark-Fehler werden gekürzt und bereinigt ausgegeben.

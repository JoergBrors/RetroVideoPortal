# Repository-Arbeitsregeln

- Netzwerkaufzeichnung und PcapToLLM-Auswertung lokal ausführen; keine externen KI- oder Netzwerkdienste.
- Niemals echte PCAP-Dateien, Secrets, SAS-URLs, Cookies, HTTP-Header oder Storage Keys exportieren.
- PcapToLLM darf nur explizite Felder aus `SAFE_FIELDS` analysieren; interne URI/Host-Werte nur zur Klassifikation nutzen.
- Originelle PCAP-Dateien, bestehende Docker-Volumes, Datenbanken und Medien nicht löschen oder überschreiben.
- Browser bleibt direkter Upload-/Streamingclient zu privaten Blobcontainern; Portal transportiert keine Videodaten.
- Upload-SAS ist blobgebunden auf einen zufällig benannten temporären Blob mit minimalen Rechten; finale Videoversionen liegen getrennt. Weder SAS-URLs noch Storage-Keys in Logs oder Dateien schreiben.
- Bereits ausgegebene SAS lassen sich nicht einzeln widerrufen. Temporäre Blobs nur nach Ablauf der letzten Upload-SAS plus Retention bereinigen; finale Blobs nie durch Upload-Cleanup löschen.
- Keine Containerumbenennung, Datenmigration, Volumenlöschung oder Azure-Ressource ohne explizite Freigabe. Alte Containerdefaults für Bestandsdaten erhalten.
- Fortschritt aus dem Browser ist `ClientReported`; nur Storage- und serverseitige Prüfung darf als verifiziert ausgewiesen werden.
- Uploadstatus, Rate-Limits und Verifizierungswiederaufnahme müssen getrennte Status-/Finalisierungspolicies behalten; globale Begrenzung nie abschalten. `Retry-After` respektieren und keinen Blob-Upload wegen eines Portal-429 wiederholen.
- Keine Produktionslasttests, Cloudressourcen, Deployments oder Veröffentlichungen.
- Tests ausschließlich mit synthetischen Testdaten. Messwerte, Empfehlungen und Hypothesen trennen.
- Installiere keine Programme ohne ausdrückliche Freigabe. Für PcapToLLM TShark/Systemanforderungen dokumentieren.
- Bei HTTP-429-Änderungen Herkunft anhand Antwortheadern unterscheiden; Hypothesen als solche kennzeichnen und keine Nachher-Messwerte ohne neuen Capture behaupten.

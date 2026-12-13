# Telemetrie und Aussagekraft

Uploadstatus speichert vom Browser gemeldete Bytes als `ClientReported`; Werte sind größenbegrenzt, monoton und zeitlich gedrosselt. Server-verifizierte Blob-Eigenschaften stehen davon getrennt und erst nach Blobabfrage/MP4-Prüfung zur Verfügung.

Playback verwendet HTML5-Ereignisse für Metadaten, Laden, Fortschritt, Play/Pause, Buffering, Seek, Zeitposition, Ende und Fehler. Gepufferte Bereiche und beobachtete Wiedergabepositionen sind clientgemeldet; native Videoelemente liefern nicht zuverlässig empfangene Bytes. Ein Ende-Ereignis beweist keine vollständige oder aufmerksame Betrachtung. Kenntnisnahme wird nur auf expliziten Klick gespeichert. Es werden keine Tracking-Pixel verwendet. Telemetrie enthält keine SAS-URL.

Downloadbytezahl bleibt unbekannt, sofern Browser/Storage sie nicht belastbar bereitstellen. Downloadfreigabe, Transfermeldung, Playback und Kenntnisnahme werden getrennt dargestellt.

Upload-Fortschritt wird lokal für die GUI aggregiert und maximal alle drei Sekunden als `ClientReported` übermittelt; parallele Blockevents erzeugen keine einzelnen Portalrequests. Finalisierungs- und Statusereignisse werden strukturiert mit Upload-ID und Verifizierungsdauer protokolliert. 429-Logs enthalten Route-Template, Policy, Korrelations-ID, Wartezeit und Komponente. Vollständige URLs, Query-Strings, SAS, Cookies, OTPs, Kennwörter, Authorization-Header und Storage Keys sind ausgeschlossen. Browserseitige Pollingtimer werden nicht als zusätzliche Videotelemetrie gespeichert. Details: [Rate Limits und Status](RATE_LIMITING.md).

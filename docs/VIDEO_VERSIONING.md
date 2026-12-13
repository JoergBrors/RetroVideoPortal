# Videoversionen

Jeder abgeschlossene Upload erhält eine eigene serverseitig bestimmte finale Blobadresse aus Upload-ID und Versionspfad. Upload-SAS ist nur für den Staging-Container gültig. Wiedergabe- und Download-SAS sind blobgebundene Lesezugriffe auf den finalen Container.

Eine erneute Übertragung überschreibt keine finale Version. Freigaben referenzieren weiterhin ihre bestehende VideoVersionId; neue Versionen verändern frühere Freigaben oder Kenntnisnahmen nicht.

Das ist anwendungsseitige Unveränderlichkeit. Storage-Administratoren mit Zugangsdaten können finale Blobs weiterhin ändern oder löschen. Es wurde keine Azure Immutability Policy/WORM aktiviert, weil dies separat entschieden werden muss und nicht mit Azurite gleichgesetzt werden kann.

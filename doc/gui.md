# GUI-Entwurf und Umsetzung 0.1.0

Deutschsprachiges Intranet im 1997er Desktopstil, nach dem bereitgestellten Screenshot: Titelleiste, Menüband, linke Marken-/Hinweisleiste, graue Flächen, dunkelblaue Akzente, geprägte Buttons und Statusleiste. Responsive Umbrüche, sichtbarer Tastaturfokus und große touchfreundliche Uploadaktionen.

## Screens

- **Anmelde-Landingpage:** Portalbeschreibung, direktes Anmeldeformular und Hinweis, dass ein Admin Konten einrichtet. Keine offene Registrierung.
- **Admin/Benutzerpflege:** Benutzer mit Admin-/Uploader-Rollen, Aktivstatus, temporäres Kennwort einmalig sichtbar, Schutz vor dem Entfernen des letzten Admins.
- **Uploader:** MP4-Auswahl oder Drag & Drop, Metadaten, Uploadstatus, Fortschritt, Größe, Rate/Restzeit, Pause/Fortsetzen und Abbruch.
- **Videos und Freigaben:** eigene Versionen, Archivstatus, Empfänger-/Ablaufdaten, Mailstatus, getrennte Kenntnisnahme, Widerruf und optional einmalige Codefreigabe.
- **Empfängeransicht:** persönlicher Freigabelink, separates Mailpit-OTP, HTML5-Player, optionaler 5-Minuten-Streaming-Link für VLC/andere externe Player, explizite Kenntnisnahme.
- **Lokales Postfach:** Mailpit zeigt synthetische `.test`-Mails. Kein realer Versand.

## Playerverhalten

Der Empfänger sieht nach erfolgreicher OTP-Prüfung einen nativen HTML5-Player mit Play/Pause, Zeitlinie, Lautstärke und Vollbild soweit der Browser es unterstützt. Die Videodatei wird über einen privaten Portalendpunkt mit Byte-Range geladen, nicht über einen öffentlichen Blob.

Für einen externen Player kann derselbe Streamingendpunkt als kurzlebige URL kopiert werden. Der Link enthält ein geschütztes Zugriffsticket, läuft nach spätestens fünf Minuten ab und wird bei jedem Request auf Widerruf/Ablauf geprüft. Bei einer einmaligen Freigabe wird der ursprüngliche Freigabelink nach dem erfolgreichen OTP-Verbrauch gesperrt; die erteilte Sitzung bleibt höchstens fünf Minuten gültig.

## Grenzen

Kamera-/Galerieauswahl wird vom Browser-Dateidialog angeboten. Eine PWA, Android Share Target, iOS Share Extension, Codec-Konvertierung und vollständige H.264/AAC-Prüfung sind nicht Teil der ausgelieferten Oberfläche. Der alte HTML-Klickdummy dient als Designreferenz und nicht als Sicherheitsbeleg.

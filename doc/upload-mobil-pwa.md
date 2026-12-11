# Upload-, Mobil- und PWA-Konzept

Stand: 0.0.1 · Entscheidungsvorschlag, nicht implementiert. Die klickbare Uploadansicht simuliert nur Bedienabläufe; sie überträgt keine Bytes.

## Zielablauf

1. Authentifizierter Uploader wählt MP4 per Dateidialog, Galerie/Dateisystem oder unterstützter Kameraaufnahme; Desktop zusätzlich Drag & Drop.
2. Portal prüft Benutzer, Uploadkontingent und konfigurierbare Größenobergrenze und erstellt Upload-ID samt temporärem Storage-Ziel.
3. Browser lädt in Blöcken direkt in einen privaten temporären Container. Status enthält Prozent, übertragenen Umfang, Rate, Restzeit, Abbruch und Wiederaufnahme.
4. Abschluss-API validiert Besitzer, Uploadsitzung, Umfang, MP4-Container und zulässige Codecs. Unvollständige oder abgelehnte Daten bleiben unveröffentlichte temporäre Objekte und werden bereinigt.
5. Portal übernimmt geprüfte Daten unter neuem, nicht überschreibbarem Versionsschlüssel. Erst danach kann eine Freigabe erstellt werden.

## Vorgeschlagene Anfangswerte

| Parameter | Vorschlag | Kommentar |
|---|---:|---|
| Maximale Datei | 2 GiB | Konfigurierbar; UI muss dieselbe Bytegrenze anzeigen |
| Blockgröße | 8 MiB | Gegen Geräte-/Netzwerkprofile testen |
| Parallelität | 4 Blöcke | Mobilfunk-/Speicherlast messen und konfigurierbar halten |
| SAS-Laufzeit | 60 Minuten | Minimal erforderliche Rechte, einzelnes zufälliges temporäres Blobziel |
| Eingabeformat | MP4 | Bestehende 0.1-Anforderung bleibt erhalten |
| Container/Codec | MP4; H.264/AAC als bevorzugtes Interoperabilitätsprofil | Dateiendung allein reicht nicht zur Validierung |
| Konvertierung | Aus | Separater späterer ADR/Freigabepunkt |

Diese Werte sind Vorschläge, keine validierten Produktgrenzen. Upload-API muss vor produktivem Einsatz Last-, Fehler- und Geräteprüfungen durchlaufen. Azure SDK unterstützt browserseitige Daten-Uploads sowie konfigurierbare Blockgröße/Parallelität; konkrete Werte müssen für das Gerät-/Netzwerkprofil gemessen werden ([Microsoft Learn: JavaScript Blob Upload](https://learn.microsoft.com/azure/storage/blobs/storage-blob-upload-javascript)).

## Zuständigkeiten und Sicherheit

- ASP.NET-Core-Portal bleibt Autorität für Identität, Eigentümer, Limits, Ablauf und Finalisierung. Direkte Storage-Übertragung darf keine Portalberechtigungen umgehen.
- SAS nicht weiter delegieren, nur für temporäres, eindeutiges Uploadziel und notwendige Operationen ausstellen, kurz befristen, nicht in Logs/URL-Telemetrie schreiben und nicht im Local-/Session-Storage persistieren.
- Begrenzte SAS-Rechte allein verhindern nicht jede Größenüberschreitung: Der Server muss Uploadlimits beim Start und beim Abschluss durchsetzen; temporärer Storage bleibt privat, quota-begrenzt und aufräumbar.
- Storage-CORS nur für bekannte HTTPS-Origin(s), notwendige Methoden/Headers und Antwortfelder. Azurite und Azure-Konfiguration werden getrennt dokumentiert und im E2E-Vertrag geprüft.
- Upload-ID und Objekt-ID zufällig und serverseitig gebunden. Abschluss ist idempotent. Nur ein erfolgreicher Prüfstatus erzeugt eine VideoVersion. Versionen werden nie überschrieben.
- Uploadsitzung führt Status, Eigentümer, erwartete/abgerechnete Bytes, Erstell-/Ablaufzeit, Blob-Key und ggf. Blockliste. Freigabedatensatz referenziert ausschließlich VideoVersion, niemals temporäre Uploads.
- Verwaiste Blobs, nicht abgeschlossene Blocklisten und abgelaufene Uploads regelmäßig bereinigen. Audit protokolliert Ereignisse ohne SAS, Tokens oder unnötige Dateiinhalte.
- Service Worker darf keine Videos, Blobs, SAS-URLs, Freigabelinks, Zugangsdaten oder Uploadrequests cachen. Angefangene Uploads nicht offline im Hintergrund fortsetzen.

## Mobile und Geräteauswahl

`input type=file` mit `accept` und optionalem `capture="environment"` kann auf unterstützten Mobilgeräten die vorhandene Bibliothek oder Aufnahmemöglichkeit anbieten. Es erzwingt jedoch keine bestimmte Geräteoberfläche; der Browser und das Betriebssystem bestimmen den Dialog. Desktop zeigt typischerweise einen normalen Dateidialog. Verfügbarkeit von Kameraauswahl unterscheidet sich nach Browser/OS ([MDN: capture](https://developer.mozilla.org/en-US/docs/Web/HTML/Reference/Attributes/capture)).

Videos können auf Telefonen sehr groß sein; Upload darf daher nur nach explizitem Start beginnen. Bei Netzwerkverlust: zuletzt bestätigte Blocke behalten, Retry mit Backoff, Berechtigung und SAS-Ablauf prüfen, bei Ablauf über Portal neue begrenzte Autorisierung beantragen. Nach Reload kann der Browser die ursprüngliche lokale Datei erneut anfordern; der Dateizugriff darf nicht als dauerhaft garantiert werden. UI muss WLAN und Mobilfunk gleich behandeln und den Nutzer über Datenverbrauch informieren, ohne Mobilfunk pauschal zu blockieren.

## PWA / Share-Target Ablauf

Für Share Target muss die Web-App installiert sein und im Manifest ein `share_target` mit Dateiannahme registrieren. Die Web Share Target API ist nicht browserübergreifend verfügbar; Empfang von Binärdateien läuft je nach Browser über POST/Service-Worker-Handling. Eingehende Dateien sind ungeprüfte Nutzereingaben. In der PWA: geteilte Datei nur in kurzlebigem Arbeitsspeicher/temporärer Verarbeitung halten; erst nach Anmeldung, Anzeige von Titel/Dateigröße und ausdrücklicher Nutzeraktion hochladen. Bei nicht angemeldetem Benutzer temporär übergebenes File möglichst im geöffneten Flow behalten; keine Datei dauerhaft in Cache/IndexedDB speichern. Falls Authentifizierung den Flow unterbricht, Dateiauswahl erneut anfordern können.

Chrome dokumentiert installierte PWA und Manifest-Registrierung als Voraussetzung; API-Empfang ist nicht universell ([Chrome for Developers: Web Share Target](https://developer.chrome.com/docs/capabilities/web-apis/web-share-target), [MDN-Kompatibilität/Definition](https://developer.mozilla.org/en-US/docs/Web/Progressive_web_apps/Manifest/Reference/share_target)). Installation benötigt HTTPS (lokale Entwicklungs-Ausnahme `localhost`); Service Worker läuft in sicherem Kontext ([MDN: Installierbare PWAs](https://developer.mozilla.org/en-US/docs/Web/Progressive_web_apps/Guides/Making_PWAs_installable), [MDN: Service Worker API](https://developer.mozilla.org/en-US/docs/Web/API/Service_Worker_API)). Ein PWA Share Target auf iOS wird nicht als MVP-Voraussetzung gesetzt. Datei-Upload aus Dateidialog/Kamera bleibt verfügbar; eine native iOS Share Extension wird für eine spätere Version erwogen.

## Daten- und Ablaufmodell

`UploadSession`: UploadId, OwnerId, TempBlobKey, Status, ExpectedBytes, ReceivedBytes, CreatedUtc, ExpiresUtc, SasIssuedUtc/Expiry, ClientResumeMetadata (nur minimal, keine SAS). `VideoVersion`: bestehender ADR-002-Datensatz plus geprüfter Container/Codec, Größe und Hash. Statusübergänge: Created → Uploading → Uploaded → Validating → Finalized; daneben Failed/Cancelled/Expired. Nur Finalized ist freigabefähig.

## Offene Fragen

- Welche Azure-/Azurite-SDK-Version und welcher Browser-SDK-Pfad werden freigegeben?
- Bedeutet „2 GB“ im Produkt 2.000.000.000 Bytes oder 2 GiB? Vorschlag oben: 2 GiB und identische Anzeige.
- Reicht H.264/AAC als verbindliches Codec-Profil oder müssen HEVC-Aufnahmen auf bestimmten Apple-Geräten ohne Konvertierung akzeptiert werden?
- Wie lange dürfen temporäre Uploads und nach Fehlern unvollständige Blöcke gehalten werden?
- Welche konkreten Mindestversionen von Android, iOS und Browsern werden unterstützt?
- Wie wird ein auf iOS eingehender Upload nach einem Login-Redirect robust wiederhergestellt?

## Risiken

- MP4-Container garantiert keinen abspielbaren Codec; HEVC wird nicht von jedem Zielbrowser/ Gerät gleich unterstützt.
- Netzwerkunterbrechung kann lokale Dateiberechtigung verlieren; SAS kann während eines langen Uploads ablaufen.
- Große Dateien beanspruchen Mobilfunkdaten, Gerätespeicher und Akku.
- Zu großzügige CORS-/SAS-Konfiguration würde Storage-Grenzen exponieren.
- Share Target API/Browser-Matrix kann sich ändern; native iOS-Anforderung vergrößert spätere Wartung.
- Klickdummy validiert weder Azure-Verhalten noch Sicherheit, Wiederaufnahme oder Medienkompatibilität.

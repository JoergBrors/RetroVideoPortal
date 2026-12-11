# ADR-009 — Integration in das native Smartphone-Teilen-Menü

**Status:** Proposed · Freigabe ausstehend
**Datum:** 2026-12-11

## Kontext

Wunsch: Video in Galerie öffnen, „Teilen“ wählen, Portal als Ziel auswählen, Datei samt Nutzerzustimmung übernehmen. Android und iOS bieten unterschiedliche PWA-Integration. Web Share Target ist nur auf unterstützten installierten PWAs verfügbar und keine universelle Webfunktion.

## Entscheidungsvorschlag

Android Share Target als 0.1-Experiment nur nach Browser-/OS-Kompatibilitätstest. Manifest nimmt MP4-Datei über POST entgegen. Empfang validiert Inhalt, hält ihn nur für den aktiven Uploadflow und verlangt vor Übertragung Anmeldung plus explizite Bestätigung. Bei fehlender Sitzung Login anbieten; wenn Dateiübergabe danach verloren geht, Datei erneut auswählen lassen. Keine automatische Übertragung. iOS-PWA wird nicht als Share-Target zugesichert. Für spätere Version native iOS-App mit minimaler Share Extension untersuchen; kein Bestandteil von 0.1.

## Betrachtete Alternativen

- `input type=file` Galerie-/Dateiauswahl: robuste Basis, aber Nutzer muss Portal zuerst öffnen.
- Android Web Share Target: gewählt als validiertes Add-on; nur installierte PWA und kompatible Browser.
- Native Android plus iOS Apps: mehr Wartung/Verteilung.
- iOS Share Extension: bessere native Integration, aber App-Store-/Signierungs-/Betriebsaufwand.

## Vorteile

Reduziert Schritte für Android-Nutzer; nutzt gemeinsame Weboberfläche; klassische Dateiauswahl bleibt Fallback.

## Nachteile

API-Support fragmentiert; Share-Payloads variieren; große Dateien, Prozessneustart und Login-Redirect können Übergabe erschweren. iOS erfordert voraussichtlich native Erweiterung für denselben Flow.

## Sicherheitsaspekte

Eingehende Daten als unvertrauenswürdig behandeln; MIME/Name nicht vertrauen, serverseitig Format und Größe prüfen. Kein Upload vor ausdrücklicher Bestätigung. Payload niemals in URL-Query übertragen; keine Freigabelinks, SAS oder Datei dauerhaft cachen. Tempdaten nach Abbruch/Timeout löschen.

## Technische Einschränkungen

Chrome dokumentiert Installation als Voraussetzung und Service Worker empfängt POST-Dateien. Die API hat begrenzte browserweite Unterstützung. iOS-/Safari-Funktionalität ist nicht MVP-Kriterium. Share-Receiver muss große Payloads ohne vollständige RAM-Kopie verarbeiten.

## Auswirkungen auf andere Komponenten

Webmanifest `share_target`, Receiverroute/Worker, temporärer Datei-Flow, Login-Rückkehr, explizite Uploadbestätigung, Telemetrie ohne Inhalt, Browser-/Telefonmatrix und E2E.

## Offene Fragen

Welche Android-Browser werden garantiert? Wie File-Objekt sicher über Logingrenze halten? Maximale Share-Payload pro OS? iOS-App-Verteilung und Datenschutz?

## Akzeptanzkriterien

- API wird nur für installierte unterstützte PWA als verfügbar dokumentiert.
- Realgeräte Android-Matrix zeigt ausgewählte App, Dateiübergabe, Login, Abbruch und Bestätigung.
- Kein Byteupload bis nach Login/Prüfung und expliziter Zustimmung.
- Bei nicht verfügbarer/unterbrochener Übergabe klarer Fallback auf Galerie/Dateiauswahl.
- Daten werden nach Fehler/Abbruch aus temporärem Speicher entfernt.
- iOS-PWA wird nicht mit nativer Share-Integration beworben; iOS Extension bleibt späterer Vorschlag.

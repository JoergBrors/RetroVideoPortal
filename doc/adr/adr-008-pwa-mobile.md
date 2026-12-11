# ADR-008 — Progressive Web App und mobile Unterstützung

**Status:** Proposed · Freigabe ausstehend
**Datum:** 2026-12-11

## Kontext

Portal soll mit einer gemeinsamen responsiven Web-Codebasis auf Desktop, Android und iOS funktionieren und optional installierbar sein. Nutzer sollen ohne native App Portal, Videoauswahl und Upload verwenden.

## Entscheidungsvorschlag

Für 0.1 responsive Web-App plus Manifest, eigene Icons, standalone display und HTTPS. Service Worker erst nach Cache-Allowlist. Nur statische Assets cachen; keine Videos, Zugangsdaten, Freigabelinks, SAS-URLs oder Uploadrequests. Upload ist im Browser bedienbar und online; native App ist keine Nutzungsvoraussetzung.

## Betrachtete Alternativen

- Responsives Web ohne Installation: geringster Aufwand, kein App-Symbol/Standalone.
- PWA mit Manifest/Service Worker: gewählt, nach Browsermatrix freigeben.
- Native Apps beider Plattformen: mehr Plattformpflege, nicht nötig für Basisnutzen.

## Vorteile

Gemeinsame Codebasis, Homescreen-Start auf unterstützten Plattformen, inkrementelle Installation und keine App-Store-Voraussetzung für Webnutzung.

## Nachteile

Installierbarkeit, Hintergrundverhalten und APIs variieren nach Browser/OS. iOS unterscheidet sich von Android. Service Worker erhöht Update-/Cache-Komplexität.

## Sicherheitsaspekte

Produktiv HTTPS. Cache nur explizit freigegebene versionierte statische Assets; private Antworten mit `no-store`/angemessenen Cache-Headern. Keine Offline-Speicherung vertraulicher Inhalte, Tokens oder Formdaten. Logout und Deploymentversion testen Cacheinvalidierung.

## Technische Einschränkungen

Manifest/Service Worker erzeugen keine Garantie für identische Installation oder OS-Integration. iOS- und Android-Mindestversionen fehlen. Lokaler `file://` Klickdummy ist keine PWA.

## Auswirkungen auf andere Komponenten

Manifest, Iconset, Hosting-Header/HTTPS, Registrierung des Workers, Cache-Review, Installationshinweis, Browser-/Gerätematrix und Releaseverfahren.

## Offene Fragen

Welche Mindestversionen/Browser? Soll PWA-Installation freiwillig sein? Welche Assets dürfen offline verfügbar sein? Wie wird Rollback bei Workerfehlern behandelt?

## Akzeptanzkriterien

- Webnutzung bleibt ohne Installation möglich.
- Unterstützte Browser können App installieren, Icon zeigen und im eigenständigen Fenster starten.
- Offline-Cache enthält ausschließlich genehmigte statische Inhalte; überprüft per Browserstorage-Inspektion.
- Videos, Zugangsdaten, Tokens, SAS, Share-Links und Uploadrequests werden nicht gecacht.
- HTTPS und Update-/Rollback-Flow sind in E2E/Pilot dokumentiert.

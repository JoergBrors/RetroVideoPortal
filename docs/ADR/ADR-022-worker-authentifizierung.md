# ADR-022: Worker-Authentifizierung

- Status: umgesetzt auf dem Zweig `claude/adoring-feynman-d1rwsz` (nicht zusammengeführt, nicht veröffentlicht)
- Datum: 2026-12-15
- Zusammenhang: [Architektur](../../doc/architecture/distributed-transcoder.md), [Worker](../../doc/worker.md), [ADR-019](ADR-019-konvertierung-und-adaptives-streaming.md)

## Ausgangslage

Externe Rechner dürfen keine Portal- oder Storage-Geheimnisse erhalten.

## Entscheidung

Jeder Worker hat eine eigene Identität (ID + zufälliger 256-Bit-Schlüssel, im Portal nur als SHA-256-Hash). Registrierung mit einmaligem Code über HTTPS, atomar verbraucht; Widerruf, Deaktivierung und Abmeldung wirken sofort. Der Schlüssel liegt im Schlüsselspeicher des Systems (DPAPI, Keychain, Secret Service, sonst Datei 0600).

## Folgen und Grenzen

Ein gestohlener Schlüssel erlaubt Aufträge dieses Workers bis zum Widerruf. Rotation ist über Neuanlage möglich; eine eigene Rotationsfunktion fehlt.

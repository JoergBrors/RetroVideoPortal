# ADR: Nativer Apple-Agent

**Status:** Code vorhanden, ungetestet

**Kontext:** Die Apple-Frameworks sind nur nativ auf macOS nutzbar, nicht in Docker.

**Entscheidung:** Kleines Swift-Programm als LaunchAgent, das selbst abholt (keine offenen Ports). Eingeschränkter Modus Vision + Textmodell auf dem Gerät, kein Private Cloud Compute.

**Verworfen:** multimodale Eingabe – für das Gerätemodell nicht belegt.

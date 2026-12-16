# ADR: Mehrere KI-Anbieter

**Status:** umgesetzt (0.2.0)

**Entscheidung:** Ein anbieterunabhängiger Dienst (Auswahl, Budget, Prompts, Prüfung) und schmale Transportklassen je Anbieter. Nur das Portal ruft Anbieter auf; Worker extrahieren. Vorhandene Bausteine (Dokumentenspeicher mit ETag, Auftragswarteschlange, Worker-Anmeldung) werden wiederverwendet.

**Folgen:** Schlüssel bleiben an einer Stelle; das Portal überträgt Bilder und braucht ausgehende Verbindungen. Eine Portalinstanz. Neue Anbieter implementieren `IVideoAiProvider`.

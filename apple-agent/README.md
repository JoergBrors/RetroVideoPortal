# Apple-Agent (optional)

**Status: nicht gebaut und nicht getestet** (auf dem Entwicklungsrechner gibt es weder macOS noch Swift). Die verwendeten APIs
(Vision; FoundationModels `SystemLanguageModel`, `LanguageModelSession`) sind vor dem ersten Einsatz mit dem installierten SDK zu prüfen.

Eingeschränkter Modus: Apple Vision liefert Motive und Text je Bild, das Textmodell auf dem Gerät formuliert daraus die Beschreibung.
Es findet keine direkte multimodale Analyse statt. Der Agent nutzt ausschließlich `SystemLanguageModel.default`, laut Apple das
Modell auf dem Gerät („on-device“, Dokumentationsstand 2026-12-16). Private Cloud Compute und andere Modelle des Frameworks
werden nicht angesprochen. Voraussetzung: ein für Apple Intelligence geeignetes Gerät mit macOS 26 oder neuer.
Das Lesen der Antwort (`response.content`) ließ sich an der Dokumentation nicht bestätigen.

1. Portal: *Videokonvertierung → Worker* → neuen Worker anlegen (Worker-ID und Code).
2. Mac (Apple Silicon): `./install.sh`
3. Portal: *KI-Videoanalyse* → Apple Intelligence aktivieren.

Befehle: `start.sh`, `stop.sh`, `diagnose.sh`, `uninstall.sh`. Ein entfernter Mac braucht HTTPS zum Portal; es wird kein Port geöffnet.

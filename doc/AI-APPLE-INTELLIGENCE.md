# Apple Intelligence (macOS-Agent)

Installation und Befehle: [apple-agent/README.md](../apple-agent/README.md). **Der Agent wurde noch nie gebaut oder ausgeführt.**

Ablauf: Der Agent meldet sich mit einer Worker-Identität, holt per ausgehender Verbindung Stapel (`POST /api/ai-agents/v1/claim`) und liefert Text zurück (`/results`). Ein Stapel gehört 15 Minuten lang genau einem Agenten. Verfügbar ist der Anbieter, wenn in den letzten 2 Minuten ein Agent mit `foundation-models` gemeldet hat.

Eingeschränkter Modus: Apple Vision (Text, Motivklassen) plus Textmodell auf dem Gerät. Das Modell sieht die Bilder nicht; die Qualität liegt voraussichtlich deutlich unter multimodalen Cloudmodellen (Vermutung, nicht gemessen). Verlangt Apple Silicon, macOS 26 und aktivierte Apple Intelligence.

Laut Apple-Dokumentation (Stand 2026-12-16) bezeichnet `SystemLanguageModel` das Modell auf dem Gerät. Das Framework kann auch Private Cloud Compute ansprechen; der Agent tut das nicht.

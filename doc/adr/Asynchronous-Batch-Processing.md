# ADR: Asynchrone Batch-Verarbeitung

**Status:** umgesetzt

**Entscheidung:** Cloudanalysen nur über Batch-APIs (günstiger, ohne Sofortbedarf). Zustand vor dem Senden speichern; bei unklarem Ausgang nie automatisch wiederholen.

**Folgen:** Ergebnisse können Stunden dauern. Ein unklarer Fall braucht eine Admin-Entscheidung – lieber das als doppelte Kosten.

# ADR-012: Serverprüfung und idempotente Uploadfinalisierung

- Status: angenommen.
- Ausgangslage: Browser kann den Blockcommit melden, aber seine Bytes nicht als serverseitig bestätigt beweisen.
- Entscheidung: Portal prüft Blobmetadaten, Größe, Blockblobtyp, ETag, MIME-Eigenschaft und MP4-Brand in einem begrenzten Bytebereich. Final-ID wird aus Upload-ID gebildet; bestätigte passende Zielversion wird wiederverwendet.
- Alternativen: Browsermeldung vertrauen; gesamte Datei durch Portal laden; zufällige Ziel-ID.
- Begründung: Direct-to-Blob bleibt erhalten, Verifikation bleibt serverseitig und Wiederholungen überschreiben keine fremde Datei.
- Konsequenzen: Separater Blob-Read für maximal 64 KiB und Storage-Kopie; temporäre SAS kann bis Ablauf weiter schreiben, aber nicht in finalen privaten Container.
- Einschränkungen: Brandprüfung beweist keine vollständige MP4-Dekodierbarkeit. ETag ist Storage-Validator, kein kryptografischer Inhaltsbeweis.
- Test: synthetische MP4-Metadaten, fehlerhafte Container und direkte Blobtests; Azurite-End-to-End muss in laufender lokaler Compose-Umgebung ausgeführt werden.

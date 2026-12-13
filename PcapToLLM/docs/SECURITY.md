# Datenschutz und Sicherheit

- TShark wird mit `shell=False` gestartet. Kein Paketpayload wird abgefragt.
- Displayfilter werden durch TShark geprüft und als einzelnes Prozessargument übergeben.
- Profildateien können nur Felder aus `SAFE_FIELDS` wählen; neue Felder benötigen eine Quellcodeänderung und Prüfung.
- IP-Adressen und Hostnamen werden standardmäßig pro Export konsistent pseudonymisiert. Es wird keine Zuordnung gespeichert.
- `-NoAnonymize` und `-IncludeHostnames` sind bewusste Offenlegungsschalter.
- Secret-Muster, URLs, E-Mail-Adressen und lokale Windows-Pfade werden vor Export entfernt; Scanner prüfen Exportdateien und ZIP-Inhalt.
- ZIP enthält nur geprüfte Ausgabedateien, niemals Quelle oder temporäre SQLite-Datei.
- Ein nicht leerer Ausgabeordner wird abgelehnt, damit fremde Dateien nicht in die ZIP gelangen.
- Quell-PCAP bleibt unverändert. Eingabe und Ausgabe dürfen nicht ineinander liegen.

Der Scanner ist regelbasiert und kann unbekannte Geheimnisformate übersehen. Vor Weitergabe sollte der Export geprüft werden. Keine anonymisierten Pseudonyme mit anderen Datensätzen verbinden: sie sind nur innerhalb eines Exports stabil.

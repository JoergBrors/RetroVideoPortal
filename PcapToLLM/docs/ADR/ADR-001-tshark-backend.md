# ADR-001: TShark als Analyse-Backend

Status: angenommen

TShark dissektiert Protokolle lokal und unterstützt PCAP/PCAPNG. Python verarbeitet ausschließlich freigegebene Felder zeilenweise. Payload-Funktionen und Shell-Aufrufe werden vermieden.

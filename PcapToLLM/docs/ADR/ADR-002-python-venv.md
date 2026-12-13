# ADR-002: Lokale Python-Umgebung

Status: angenommen

Eine projektlokale `.venv` trennt Python-Ausführung von Systempaketen. Das Projekt nutzt zur Laufzeit nur die Standardbibliothek und registriert seinen Quellcode lokal ohne Paketdownload.

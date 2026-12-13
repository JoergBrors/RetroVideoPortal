# Verwendung

Weitere Profile: `performance`, `tcp-windows`, `azure-upload`, `azure-download`, `azure-streaming`, `docker-performance`, `connection-failures`, `full`. `-BucketSeconds` nimmt `0.1`, `0.25`, `0.5`, `1`, `5` oder `10`.

```powershell
.\Run.ps1 -Input .\input\upload.pcapng -Profile azure-upload -BucketSeconds 1
.\Run.ps1 -Input .\input\capture.pcapng -Profile tcp-windows
.\Run.ps1 -Input .\input\streaming.pcapng -Profile azure-streaming -MaxTokens 50000 -BucketSeconds 0.5
.\Run.ps1 -Compare .\output\case_a, .\output\case_b, .\output\case_c
```

Der Vergleich akzeptiert vorhandene Analyseordner oder Rohmitschnitte. Rohmitschnitte werden temporär mit `performance` analysiert. P0-Aggregate umfassen HTTP-Sichtbarkeit/Status, Durchsatz und TCP-Fenster und werden unabhängig von Einzelereignislimits geschrieben. Details können adaptiv gekürzt sein; Manifest und Report zeigen Umfang und Kürzung.

## Interaktiv

`.\Run.ps1` zeigt ein Menü. Zuerst über Menüpunkt 1 eine Aufnahme auswählen. Dann Profil starten. Der Dateidialog ist optional; wenn er nicht verfügbar ist, kann ein Pfad eingegeben werden.

## Nicht interaktiv

```powershell
.\Run.ps1 -Input '.\input\aufnahme.pcapng' -Profile general
.\Run.ps1 -Input '.\input\aufnahme.pcapng' -Profile azure-blob -Output '.\output\azure'
.\Run.ps1 -Input '.\input\aufnahme.pcapng' -Filter 'tcp.stream == 5' -MaxPackets 5000
.\Run.ps1 -Input '.\input\aufnahme.pcapng' -Profile streaming -StartSeconds 10 -EndSeconds 300 -CreateZip
```

Pfade mit Leerzeichen und Umlauten in einfache Anführungszeichen setzen. Gültige Profile sind in `config/profiles` abgelegt. Ein benutzerdefiniertes Profil kann eine Teilmenge der sicheren Feldliste, Bereiche, Prioritäten und Ereignis-/Paketgrenzen festlegen. Ein Profil kann die Export-Whitelists nicht erweitern.

`MaxPackets` begrenzt ausschließlich `packets.jsonl`; Gesamtstatistiken berücksichtigen alle passenden Pakete. Event-Grenzen stammen aus dem Profil. Wenn Token- oder Bytebudget überschritten wird, kürzt der Export ganze Detaildatensätze und führt Auslassungen im Manifest auf.

## Interpretieren

TCP-Retransmissionen, Duplikat-ACKs, Zeitlücken und Durchsatz sind Mitschnittindikatoren, keine alleinige Fehlerursache. Frame-Byte zählen erneut übertragene Frames mit. Azure-Ressourcen-Kategorien basieren auf DNS-Antworten, sichtbarem TLS-SNI und Ports, soweit vorhanden. Eine Port-basierte Richtungsangabe ist nur ein Hinweis. TLS verhindert regelmäßig die Sicht auf HTTP-Header und Blob-Aktionen. Datenverkehr beweist keine Videowiedergabe.

Für LLM-Analyse `START_HERE.md`, `summary.json`, `REPORT.md` und `LLM_PROMPT.md` zusammen mit den benötigten Ereignisdateien bereitstellen. ZIP ist optional und enthält nur Exportdaten.

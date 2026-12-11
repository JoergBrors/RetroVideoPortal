# Mitwirken

## Lokale Einrichtung

1. .NET 10 SDK und Docker Desktop/Compose installieren.
2. `.env.example` als `.env` kopieren.
3. `./scripts/init-admin.ps1` in PowerShell (oder `./scripts/init-admin.sh` in Bash) startet den lokalen Stack und richtet den ersten Admin interaktiv ein. Das Kennwort braucht mindestens 12 Zeichen, Groß- und Kleinbuchstaben, eine Zahl und ein Sonderzeichen.

## Änderung prüfen

```powershell
$env:DOTNET_CLI_HOME = Join-Path (Get-Location) '.task-dotnet-home'
dotnet restore RetroVideoPortal.slnx
dotnet build RetroVideoPortal.slnx --configuration Release
dotnet test RetroVideoPortal.slnx
git diff --check
```

Neue Sicherheitsregeln gehören in Tests und in die Dokumentation. Keine echten `.env`-Dateien, Storage-Keys, Passwörter, Mails oder Videos committen. Kein Azure-Deployment oder externer Mailversand aus lokaler Entwicklung.

[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$Python=Join-Path $PSScriptRoot '.venv\Scripts\python.exe'
if(-not (Test-Path -LiteralPath $Python)){throw 'Python-Umgebung fehlt. Bitte zuerst .\Setup.ps1 ausführen.'}
& $Python -m unittest discover -s (Join-Path $PSScriptRoot 'tests') -v
if($LASTEXITCODE -ne 0){throw "Tests fehlgeschlagen (Exitcode $LASTEXITCODE)."}

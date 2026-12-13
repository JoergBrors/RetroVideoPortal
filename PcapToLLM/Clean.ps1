[CmdletBinding()]
param([switch]$RemoveEnvironment,[switch]$RemoveOutput,[switch]$All)
$ErrorActionPreference='Stop'; $Root=$PSScriptRoot
$targets=@()
if($All){$RemoveEnvironment=$true;$RemoveOutput=$true}
if($RemoveEnvironment){$targets+=Join-Path $Root '.venv'}
if($RemoveOutput){$targets+=Join-Path $Root 'output'}
if(-not $targets){Write-Host 'Keine Aktion: nutze -RemoveEnvironment, -RemoveOutput oder -All.';exit 0}
$resolvedRoot=[IO.Path]::GetFullPath($Root).TrimEnd('\')+'\'
foreach($target in $targets){
    $resolved=[IO.Path]::GetFullPath($target)
    if(-not $resolved.StartsWith($resolvedRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'Sicherheitsstopp: Löschziel liegt außerhalb des Projektordners.'}
    if(Test-Path -LiteralPath $resolved){$answer=Read-Host "Ordner löschen: $resolved ? (j/N)";if($answer -notin @('j','J','ja','JA')){Write-Host 'Übersprungen.';continue};Remove-Item -LiteralPath $resolved -Recurse -Force;Write-Host "Gelöscht: $resolved"}
}
Write-Host 'Eingabeverzeichnis und Originalmitschnitte werden nicht gelöscht.'

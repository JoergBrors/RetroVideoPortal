[CmdletBinding()]
param([switch]$InstallDependencies)
$ErrorActionPreference='Stop'
$Root=$PSScriptRoot; $Venv=Join-Path $Root '.venv'; $Py=Join-Path $Venv 'Scripts\python.exe'
$PythonExe=$null; $PythonArgs=@()
if(Get-Command py -ErrorAction SilentlyContinue){ & py -3 --version *> $null; if($LASTEXITCODE -eq 0){$PythonExe='py';$PythonArgs=@('-3')} }
if(-not $PythonExe -and (Get-Command python -ErrorAction SilentlyContinue)){ & python --version *> $null; if($LASTEXITCODE -eq 0){$PythonExe='python'} }
if (-not $PythonExe -and $InstallDependencies) {
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) { throw 'WinGet fehlt. Installiere Python 3.11+ manuell.' }
    $null=winget search --id Python.Python.3.12 --exact; if ($LASTEXITCODE -ne 0) { throw 'WinGet-Paket-ID Python.Python.3.12 wurde nicht gefunden.' }
    winget install --id Python.Python.3.12 --exact --accept-package-agreements --accept-source-agreements
    if(Get-Command py -ErrorAction SilentlyContinue){ & py -3 --version *> $null; if($LASTEXITCODE -eq 0){$PythonExe='py';$PythonArgs=@('-3')} }
    if(-not $PythonExe -and (Get-Command python -ErrorAction SilentlyContinue)){ & python --version *> $null; if($LASTEXITCODE -eq 0){$PythonExe='python'} }
}
if (-not $PythonExe) { throw 'Python 3.11+ fehlt. Installiere Python oder rufe Setup.ps1 -InstallDependencies auf.' }
$versionText = & $PythonExe @PythonArgs --version
if ($versionText -notmatch 'Python (\d+)\.(\d+)') { throw 'Python-Version konnte nicht geprüft werden.' }
if ([int]$Matches[1] -lt 3 -or ([int]$Matches[1] -eq 3 -and [int]$Matches[2] -lt 11)) { throw 'Python 3.11 oder neuer ist erforderlich.' }
if (-not (Test-Path -LiteralPath $Py)) { & $PythonExe @PythonArgs -m venv $Venv; if($LASTEXITCODE -ne 0){throw 'Virtuelle Umgebung konnte nicht erstellt werden.'} }
$sitePackages=& $Py -c 'import sysconfig; print(sysconfig.get_paths()["purelib"])'
if($LASTEXITCODE -ne 0){throw 'Python site-packages-Pfad konnte nicht ermittelt werden.'}
[IO.File]::WriteAllText((Join-Path $sitePackages 'pcap_to_llm_local.pth'),(Join-Path $Root 'src'),[Text.UTF8Encoding]::new($false))
foreach($dir in @('input','output','logs')) { New-Item -ItemType Directory -Force -Path (Join-Path $Root $dir) | Out-Null }
$tsharkCandidates=@((Get-Command tshark -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),'C:\Program Files\Wireshark\tshark.exe','C:\Program Files (x86)\Wireshark\tshark.exe')
$tshark=$tsharkCandidates | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
if(-not $tshark -and $InstallDependencies){ if(-not (Get-Command winget -ErrorAction SilentlyContinue)){throw 'WinGet fehlt; Wireshark bitte manuell installieren.'}; $null=winget search --id WiresharkFoundation.Wireshark --exact; if($LASTEXITCODE -ne 0){throw 'WinGet-Paket-ID WiresharkFoundation.Wireshark wurde nicht gefunden.'}; winget install --id WiresharkFoundation.Wireshark --exact --accept-package-agreements --accept-source-agreements; $tsharkCandidates=@('C:\Program Files\Wireshark\tshark.exe','C:\Program Files (x86)\Wireshark\tshark.exe'); $tshark=$tsharkCandidates | Where-Object {Test-Path -LiteralPath $_} | Select-Object -First 1 }
if(-not $tshark){throw 'TShark fehlt. Installiere Wireshark oder setze TSHARK_PATH.'}
$env:TSHARK_PATH=$tshark
& $Py -m pcap_to_llm --check
if($LASTEXITCODE -ne 0){throw 'TShark-Prüfung fehlgeschlagen.'}
& $Py -m unittest discover -s (Join-Path $Root 'tests') -v
if($LASTEXITCODE -ne 0){throw 'Funktionstest fehlgeschlagen.'}
Write-Host "Setup abgeschlossen. Python: $versionText | TShark: $tshark | Venv: $Py"

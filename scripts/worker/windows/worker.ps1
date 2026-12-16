<#
 rvp-worker unter Windows: als geplante Aufgabe des aktuellen Benutzers (keine Administratorrechte, kein Systemdienst).
 Reihenfolge: 1) Binärdatei bauen oder besorgen  2) worker.ps1 install -Binary <Pfad>  3) rvp-worker register ...  4) worker.ps1 start
 Aktionen: install | update | start | stop | uninstall | benchmark
#>
param(
    [Parameter(Mandatory, Position = 0)][ValidateSet('install', 'update', 'start', 'stop', 'uninstall', 'benchmark')][string]$Action,
    [string]$Binary,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'rvp-worker\bin'),
    # Mit -Tray wird rvp-worker-tray.exe installiert und bei der Anmeldung im Infobereich gestartet (-Binary zeigt dann auf diese Datei).
    [switch]$Tray
)
$ErrorActionPreference = 'Stop'
$task = 'rvp-worker'
$processName = if ($Tray) { 'rvp-worker-tray' } else { 'rvp-worker' }
$exe = Join-Path $InstallDir "$processName.exe"

function Stop-Worker {
    Stop-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue
    Get-Process -Name $processName -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force -ErrorAction SilentlyContinue
}
function Copy-Binary {
    if (-not $Binary -or -not (Test-Path $Binary)) { throw "Bitte -Binary <Pfad zu rvp-worker.exe> angeben (siehe scripts/worker/publish.ps1)." }
    New-Item -ItemType Directory -Force $InstallDir | Out-Null
    Copy-Item $Binary $exe -Force
}

switch ($Action) {
    'install' {
        Copy-Binary
        $run = if ($Tray) { New-ScheduledTaskAction -Execute $exe } else { New-ScheduledTaskAction -Execute $exe -Argument 'run' }
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
        $settings = New-ScheduledTaskSettingsSet -RestartCount 5 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([TimeSpan]::Zero) `
            -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
        # Eingeschränkte Rechte: läuft als der angemeldete Benutzer, nie als SYSTEM.
        $principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Limited
        Register-ScheduledTask -TaskName $task -Action $run -Trigger $trigger -Settings $settings -Principal $principal -Force | Out-Null
        "Installiert nach $InstallDir. Nächste Schritte: rvp-worker register ... und danach: worker.ps1 start"
    }
    'update' { Stop-Worker; Copy-Binary; Start-ScheduledTask -TaskName $task; 'Aktualisiert und gestartet. Konfiguration und Schlüssel bleiben erhalten.' }
    'start' { Start-ScheduledTask -TaskName $task; 'Gestartet.' }
    'stop' { Stop-Worker; 'Gestoppt.' }
    'uninstall' {
        Stop-Worker
        Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction SilentlyContinue
        Remove-Item $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
        'Entfernt. Konfiguration und Schlüssel liegen noch unter %LOCALAPPDATA%\rvp-worker; zum Löschen vorher "rvp-worker unregister" ausführen.'
    }
    'benchmark' { & $exe benchmark --jobs 1,2,4 --report }
}

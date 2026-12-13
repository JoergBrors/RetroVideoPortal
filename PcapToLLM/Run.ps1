[CmdletBinding()]
param(
    [Alias('Input','InputPath')][string]$InputFile,
    [string[]]$Compare,
    [string]$Output,
    [ValidatePattern('^[a-z][a-z0-9-]{0,40}$')][string]$Profile = 'general',
    [string]$Filter,
    [ValidateRange(1,100000)][int]$MaxPackets = 2000,
    [ValidateSet('compact','standard','detailed','extended','unlimited')][string]$BudgetMode = 'standard',
    [ValidateRange(0,10000000)][int]$MaxTokens = 0,
    [ValidateRange(1,1000)][int]$MaxSizeMB = 5,
    [ValidateSet('0.1','0.25','0.5','1','5','10')][string]$BucketSeconds = '1',
    [ValidateRange(0,[double]::MaxValue)][double]$StartSeconds,
    [ValidateRange(0,[double]::MaxValue)][double]$EndSeconds,
    [ValidateRange(0,2147483647)][int]$TcpStream,
    [switch]$Anonymize,
    [switch]$NoAnonymize,
    [switch]$IncludeHostnames,
    [switch]$CreateZip,
    [switch]$OpenOutput,
    [switch]$Help
)
$ErrorActionPreference = 'Stop'
$ProjectRoot = $PSScriptRoot
$Python = Join-Path $ProjectRoot '.venv\Scripts\python.exe'
$HasStartSeconds = $PSBoundParameters.ContainsKey('StartSeconds')
$HasEndSeconds = $PSBoundParameters.ContainsKey('EndSeconds')
$HasTcpStream = $PSBoundParameters.ContainsKey('TcpStream')
$HasMaxTokens = $PSBoundParameters.ContainsKey('MaxTokens')

function Show-HelpText {
    Write-Host 'PCAP TO LLM ANALYZER'
    Write-Host '  .\Run.ps1 -Input .\input\capture.pcapng [-Profile general] [-Output .\output\case]'
    Write-Host '  Profiles: general, errors, azure-blob, streaming, dns, tls, docker, performance, tcp-windows, azure-upload, azure-download, azure-streaming, docker-performance, connection-failures, full'
    Write-Host '  Optional: -Filter, -MaxPackets, -BudgetMode, -MaxTokens, -MaxSizeMB, -BucketSeconds (0.1/0.25/0.5/1/5/10), -StartSeconds, -EndSeconds, -TcpStream, -NoAnonymize, -IncludeHostnames, -CreateZip, -OpenOutput'
    Write-Host '  Compare: .\Run.ps1 -Compare .\output\case_a,.\output\case_b [-Output .\output\comparison]'
}
if ($Help) { Show-HelpText; exit 0 }
if (-not (Test-Path -LiteralPath $Python -PathType Leaf)) { throw 'Python-Umgebung fehlt. Bitte zuerst .\Setup.ps1 ausführen.' }

function Invoke-Analysis([string]$ChosenPath, [string]$ChosenProfile, [string]$ChosenFilter = '') {
    $argsList = @('-m','pcap_to_llm','--input',$ChosenPath,'--profile',$ChosenProfile,
        '--max-packets',[string]$MaxPackets,'--budget-mode',$BudgetMode,'--max-size-mb',[string]$MaxSizeMB,'--bucket-seconds',$BucketSeconds)
    if ($HasMaxTokens) { $argsList += @('--max-tokens',[string]$MaxTokens) }
    if ($Output) { $argsList += @('--output',$Output) }
    if ($ChosenFilter) { $argsList += @('--filter',$ChosenFilter) }
    if ($HasStartSeconds) { $argsList += @('--start-seconds',[string]$StartSeconds) }
    if ($HasEndSeconds) { $argsList += @('--end-seconds',[string]$EndSeconds) }
    if ($HasTcpStream) { $argsList += @('--tcp-stream',[string]$TcpStream) }
    if ($NoAnonymize) { $argsList += '--no-anonymize' } else { $argsList += '--anonymize' }
    if ($IncludeHostnames) { $argsList += '--include-hostnames' }
    if ($CreateZip) { $argsList += '--create-zip' }
    if ($OpenOutput) { $argsList += '--open-output' }
    if ($VerbosePreference -eq 'Continue') { $argsList += '--verbose' }
    & $Python @argsList
    if ($LASTEXITCODE -ne 0) { throw "Analyse fehlgeschlagen (Exitcode $LASTEXITCODE)." }
}

if ($InputFile -and $Compare) { throw 'Bitte -Input oder -Compare verwenden, nicht beides.' }
if ($Compare) {
    if ($Compare.Count -lt 2) { throw '-Compare benötigt mindestens zwei Analyseordner oder Mitschnitte.' }
    $argsList = @('-m','pcap_to_llm','--compare') + @($Compare | ForEach-Object { (Resolve-Path -LiteralPath $_).Path })
    if ($Output) { $argsList += @('--output',$Output) }
    & $Python @argsList
    if ($LASTEXITCODE -ne 0) { throw "Vergleich fehlgeschlagen (Exitcode $LASTEXITCODE)." }
    exit 0
}
if ($InputFile) { Invoke-Analysis (Resolve-Path -LiteralPath $InputFile).Path $Profile $Filter; exit 0 }
if ($Output -or $Filter -or $NoAnonymize -or $IncludeHostnames -or $CreateZip -or $OpenOutput -or
    $PSBoundParameters.ContainsKey('Profile') -or $PSBoundParameters.ContainsKey('MaxPackets') -or $PSBoundParameters.ContainsKey('BucketSeconds') -or
    $HasMaxTokens -or $PSBoundParameters.ContainsKey('BudgetMode') -or $PSBoundParameters.ContainsKey('MaxSizeMB') -or
    $HasStartSeconds -or $HasEndSeconds -or $HasTcpStream) {
    throw 'Nicht-interaktiver Aufruf benötigt -Input.'
}
$selected = $null
while ($true) {
    Clear-Host
    Write-Host '============================================'
    Write-Host '          PCAP TO LLM ANALYZER'
    Write-Host '============================================'
    @('1. PCAPNG-Datei auswählen','2. Allgemeine Netzwerkanalyse','3. Fehleranalyse','4. TCP-Verbindungen analysieren','5. DNS analysieren','6. TLS und HTTPS analysieren','7. Azure Blob Storage analysieren','8. Video-Streaming analysieren','9. Docker-Netzwerk analysieren','10. Benutzerdefinierter Wireshark-Filter','11. Vollständigen LLM-Export erstellen','12. Letzten Export öffnen','13. Umgebung überprüfen','14. TCP-Zero-Window-Analyse','15. Upload/Download-Performance','16. Verbindungsfehler und IPv4/IPv6','0. Beenden') | ForEach-Object { Write-Host $_ }
    $choice = Read-Host 'Auswahl'
    if ($choice -eq '0') { break }
    if ($choice -eq '1') {
        try { Add-Type -AssemblyName System.Windows.Forms; $dialog = New-Object System.Windows.Forms.OpenFileDialog; $dialog.Filter='PCAP/PCAPNG (*.pcap;*.pcapng;*.cap)|*.pcap;*.pcapng;*.cap|Alle Dateien (*.*)|*.*'; if ($dialog.ShowDialog() -eq 'OK') { $selected=$dialog.FileName } }
        catch { $selected = Read-Host 'Dateipfad eingeben' }
        continue
    }
    if ($choice -eq '13') { & $Python -m pcap_to_llm --check; Read-Host 'Enter zum Fortfahren' | Out-Null; continue }
    if ($choice -eq '12') { $last = Get-ChildItem (Join-Path $ProjectRoot 'output') -Directory | Sort-Object LastWriteTime -Descending | Select-Object -First 1; if ($last) { Invoke-Item $last.FullName }; continue }
    if (-not $selected) { Write-Warning 'Bitte zuerst eine PCAP-Datei auswählen.'; Read-Host 'Enter zum Fortfahren' | Out-Null; continue }
    $map = @{ '2'='general'; '3'='errors'; '4'='general'; '5'='dns'; '6'='tls'; '7'='azure-blob'; '8'='streaming'; '9'='docker'; '10'='general'; '11'='full'; '14'='tcp-windows'; '15'='performance'; '16'='connection-failures' }
    if (-not $map.ContainsKey($choice)) { continue }
    $chosenFilter = if ($choice -eq '10') { Read-Host 'Wireshark-Displayfilter eingeben' } elseif ($choice -eq '4') { 'tcp' } else { '' }
    try { Invoke-Analysis $selected $map[$choice] $chosenFilter }
    catch { Write-Error $_ }
    Read-Host 'Enter zum Fortfahren' | Out-Null
}

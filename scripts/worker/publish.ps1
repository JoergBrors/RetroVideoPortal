<#
 Baut den Worker eigenständig (self-contained, eine Datei) für die gewünschten Plattformen nach artifacts/worker/<RID>.
 Es werden weder Programme installiert noch Signaturen erzeugt. FFmpeg ist nicht enthalten (siehe doc/worker.md).
 Aufruf: ./scripts/worker/publish.ps1 [-Rids osx-arm64,win-x64]
#>
param([string[]]$Rids = @('linux-x64', 'linux-arm64', 'osx-arm64', 'osx-x64', 'win-x64', 'win-arm64'))
$ErrorActionPreference = 'Stop'
$Rids = $Rids | ForEach-Object { $_ -split ',' }
$root = Resolve-Path (Join-Path $PSScriptRoot '../..')
foreach ($rid in $Rids) {
    $out = Join-Path $root "artifacts/worker/$rid"
    dotnet publish (Join-Path $root 'src/RetroVideoPortal.Transcoder') -c Release -r $rid --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $out -m:1 -nodeReuse:false
    if ($LASTEXITCODE -ne 0) { throw "Veröffentlichung für $rid fehlgeschlagen." }
    dotnet publish (Join-Path $root 'src/RetroVideoPortal.Tray') -c Release -r $rid --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $out -m:1 -nodeReuse:false
    if ($LASTEXITCODE -ne 0) { throw "Veröffentlichung des Tray-Programms für $rid fehlgeschlagen." }
    foreach ($file in Get-ChildItem $out -Filter 'rvp-worker*') { "{0}: {1} ({2:N1} MB)" -f $rid, $file.Name, ($file.Length / 1MB) }
}

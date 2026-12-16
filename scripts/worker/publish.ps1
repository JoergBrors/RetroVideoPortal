<#
 Baut den Worker eigenständig (self-contained, eine Datei) für die gewünschten Plattformen nach artifacts/worker/<RID>.
 Es werden weder Programme installiert noch Signaturen erzeugt. FFmpeg ist nicht enthalten (siehe doc/worker.md).
 Aufruf: ./scripts/worker/publish.ps1 [-Rids osx-arm64,win-x64]
#>
param([string[]]$Rids = @('linux-x64', 'linux-arm64', 'osx-arm64', 'osx-x64', 'win-x64', 'win-arm64'))
$ErrorActionPreference = 'Stop'
$Rids = $Rids | ForEach-Object { $_ -split ',' }
$root = Resolve-Path (Join-Path $PSScriptRoot '../..')
$version = ([xml](Get-Content (Join-Path $root 'src/RetroVideoPortal.Transcoder/RetroVideoPortal.Transcoder.csproj'))).Project.PropertyGroup.Version
$commit = git -C $root rev-parse --short=7 HEAD 2>$null
if ($commit) { $version = "$version+$commit" }
foreach ($rid in $Rids) {
    $out = Join-Path $root "artifacts/worker/$rid"
    $trayOut = Join-Path $root "artifacts/tray/$rid"
    $common = @('-c', 'Release', '-r', $rid, '--self-contained', 'true', '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true', '-p:DebugType=None', '-m:1', '-nodeReuse:false')
    # 1) Tray bauen, 2) in den Agent einbetten: pro System entsteht genau eine Datei.
    dotnet publish (Join-Path $root 'src/RetroVideoPortal.Tray') @common -o $trayOut
    if ($LASTEXITCODE -ne 0) { throw "Veröffentlichung des Tray-Programms für $rid fehlgeschlagen." }
    $tray = Get-ChildItem $trayOut -Filter 'rvp-worker-tray*' | Select-Object -First 1
    dotnet publish (Join-Path $root 'src/RetroVideoPortal.Transcoder') @common "-p:EmbedTray=$($tray.FullName)" -o $out
    if ($LASTEXITCODE -ne 0) { throw "Veröffentlichung für $rid fehlgeschlagen." }
    Set-Content (Join-Path $out 'version.txt') $version
    foreach ($old in Get-ChildItem $out -Filter 'rvp-worker-tray*') { Remove-Item $old.FullName }
    foreach ($file in Get-ChildItem $out -Filter 'rvp-worker*') { "{0}: {1} ({2:N1} MB)" -f $rid, $file.Name, ($file.Length / 1MB) }
}

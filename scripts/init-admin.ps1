Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

docker compose up -d --build portal azurite mailpit
docker compose exec portal dotnet RetroVideoPortal.Web.dll --init-admin

#!/usr/bin/env sh
set -eu
docker compose up -d --build portal azurite mailpit
docker compose exec portal dotnet RetroVideoPortal.Web.dll --init-admin

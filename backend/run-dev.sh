#!/usr/bin/env bash
# Starts the API for local development with the secrets in .env.development and .secrets/.
set -euo pipefail
cd "$(dirname "$0")"

set -a
[ -f .env.development ] && source .env.development
set +a

if [ -f .secrets/fcm-service-account.json ]; then
  export Notifications__FcmServiceAccountJson="$(cat .secrets/fcm-service-account.json)"
fi

export ConnectionStrings__Main="${ConnectionStrings__Main:-Host=localhost;Database=healthmarket_dev;Username=$USER}"
exec dotnet run --project src/HealthMarket.Api --launch-profile http

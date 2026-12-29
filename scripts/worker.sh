#!/usr/bin/env bash
# Runs the background worker with the restricted database login. Its health checks are on http://127.0.0.1:5081.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
. scripts/env.sh
unset ConnectionStrings__Admin MSSQL_SA_PASSWORD
exec dotnet run --project src/PowerOps.Worker

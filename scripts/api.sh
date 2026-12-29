#!/usr/bin/env bash
# Runs the API on http://127.0.0.1:5080 with the restricted database login.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
. scripts/env.sh
unset ConnectionStrings__Admin MSSQL_SA_PASSWORD
exec dotnet run --project src/PowerOps.Api

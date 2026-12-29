#!/usr/bin/env bash
# Applies migrations and demo data. Safe to run again.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
. scripts/env.sh
dotnet run --project src/PowerOps.Api -- migrate

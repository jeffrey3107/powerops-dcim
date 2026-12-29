#!/usr/bin/env bash
# A short load experiment. The numbers describe this computer, not a production system.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
export Simulator__Enabled=false
exec scripts/isolated.sh dotnet tests/PowerOps.LoadTest/bin/Release/net10.0/PowerOps.LoadTest.dll

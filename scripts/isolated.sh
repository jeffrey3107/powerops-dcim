#!/usr/bin/env bash
# Starts a second copy of the app with its own database and queues, runs a command against it, then removes it all.
# Usage: scripts/isolated.sh <command> [arguments]
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
. scripts/env.sh
root=$PWD
name="PowerOps_Isolated_$(openssl rand -hex 4)"
# Later settings win, so this replaces the database in the address.
export ConnectionStrings__Admin="$ConnectionStrings__Admin;Database=$name" ConnectionStrings__PowerOps="$ConnectionStrings__Admin;Database=$name"
export RabbitMq__Prefix="$name" ASPNETCORE_ENVIRONMENT=Development
export POWEROPS_API=http://127.0.0.1:5090 POWEROPS_WEB_PORT=5174 POWEROPS_WEB=http://127.0.0.1:5174
logs=$(mktemp -d); pids=()
finish() {
  code=$?
  for p in "${pids[@]}"; do kill "$p" 2>/dev/null || true; done
  for p in "${pids[@]}"; do wait "$p" 2>/dev/null || true; done
  dotnet "$root/tests/PowerOps.LoadTest/bin/Release/net10.0/PowerOps.LoadTest.dll" cleanup || code=1
  [ $code = 0 ] || { echo "Failed. Logs of the app are in $logs" >&2; tail -n 15 "$logs"/*; }
  exit $code
}
dotnet build -c Release -v q
trap finish EXIT
run() { (cd "$root/src/$1" && exec dotnet "bin/Release/net10.0/$1.dll" "${@:2}"); }
run PowerOps.Api migrate >"$logs/migrate" 2>&1
(cd src/PowerOps.Api && exec dotnet bin/Release/net10.0/PowerOps.Api.dll --urls "$POWEROPS_API") >"$logs/api" 2>&1 & pids+=($!)
(cd src/PowerOps.Worker && exec dotnet bin/Release/net10.0/PowerOps.Worker.dll --urls http://127.0.0.1:5091) >"$logs/worker" 2>&1 & pids+=($!)
(cd src/powerops-web && exec node node_modules/vite/bin/vite.js) >"$logs/web" 2>&1 & pids+=($!)
for url in "$POWEROPS_API/health/ready" http://127.0.0.1:5091/health/ready "$POWEROPS_WEB"; do
  for i in $(seq 60); do curl -sf -o /dev/null "$url" && break; [ "$i" -lt 60 ] || { echo "$url did not start" >&2; exit 1; }; sleep 0.5; done
done
"$@"

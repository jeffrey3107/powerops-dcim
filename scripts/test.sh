#!/usr/bin/env bash
# Runs all three suites at once. The integration suite needs SQL Server from the infra repo.
set -uo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
. scripts/env.sh
dotnet build -v q || exit 1
logs=$(mktemp -d)
dotnet test tests/PowerOps.UnitTests --no-build >"$logs/unit" 2>&1 & unit=$!
dotnet test tests/PowerOps.IntegrationTests --no-build >"$logs/integration" 2>&1 & integration=$!
(cd src/powerops-web && npm run typecheck && npm test) >"$logs/web" 2>&1 & web=$!
failed=0
wait $unit || failed=1; wait $integration || failed=1; wait $web || failed=1
for suite in unit integration web; do echo "== $suite"; tail -n "${TAIL:-15}" "$logs/$suite"; done
exit $failed

#!/usr/bin/env bash
# Browser tests, using the installed Google Chrome.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
[ -d tests/e2e/node_modules ] || npm ci --prefix tests/e2e
exec scripts/isolated.sh npm test --prefix tests/e2e

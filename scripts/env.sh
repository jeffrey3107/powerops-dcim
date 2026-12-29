# Source this. Reads the local passwords from the infra repo and exports connection strings.
_infra="${POWEROPS_INFRA:-$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)/powerops-dcim-infra}"
[ -f "$_infra/.env" ] || { echo "Missing $_infra/.env. Run scripts/up.sh in the infra repo first." >&2; exit 1; }
set -a; . "$_infra/.env"; set +a
_server="Server=127.0.0.1,${MSSQL_PORT};Database=PowerOps;Encrypt=True;TrustServerCertificate=True"
export ConnectionStrings__PowerOps="$_server;User Id=powerops_app;Password=$POWEROPS_APP_PASSWORD"
export ConnectionStrings__Admin="$_server;User Id=sa;Password=$MSSQL_SA_PASSWORD"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
if [ -x "$HOME/.dotnet/dotnet" ]; then export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"; fi

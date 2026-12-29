# Source this from bash. Reads the local passwords from the infra repo and exports the settings.
# Without an infra repo, as in CI, it uses ConnectionStrings__Admin and RabbitMq__* from the environment.
# Set POWEROPS_INFRA to use a folder somewhere else.
_beside="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
_infra="${POWEROPS_INFRA:-$_beside/aws-terraform-public/powerops-dcim}"
if [ -z "${POWEROPS_INFRA:-}" ] && [ ! -f "$_infra/.env" ] && [ -f "$_beside/powerops-dcim-infra/.env" ]; then _infra="$_beside/powerops-dcim-infra"; fi
if [ -f "$_infra/.env" ]; then
  set -a; . "$_infra/.env"; set +a
  _server="Server=127.0.0.1,${MSSQL_PORT};Database=PowerOps;Encrypt=True;TrustServerCertificate=True"
  export ConnectionStrings__PowerOps="$_server;User Id=powerops_app;Password=$POWEROPS_APP_PASSWORD"
  export ConnectionStrings__Admin="$_server;User Id=sa;Password=$MSSQL_SA_PASSWORD"
  # Set POWEROPS_NO_BROKER=1 to run everything in the API process, without RabbitMQ or the worker.
  if [ -z "${POWEROPS_NO_BROKER:-}" ]; then export RabbitMq__Host=127.0.0.1 RabbitMq__Port="$RABBITMQ_PORT" RabbitMq__Password="$RABBITMQ_PASSWORD"; fi
elif [ -z "${ConnectionStrings__Admin:-}" ]; then
  echo "Missing $_infra/.env. Run scripts/up.sh in the infra repo first." >&2; exit 1
fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
if [ -x "$HOME/.dotnet/dotnet" ]; then export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"; fi

# PowerOps DCIM

A personal proof of concept for managing simulated data center infrastructure: power, capacity, telemetry freshness and alerts. All data is synthetic. It connects to no real equipment and was not built for or by any employer.

![Overview](docs/images/overview.jpg)
![Alerts](docs/images/alerts.jpg)
![Rack reservation refused by the power limit](docs/images/rack-reservation.jpg)
![Power path](docs/images/power-path.jpg)

## Repositories

| Repo | Holds |
|---|---|
| `powerops-dcim-code` | The API, web app, tests and docs (this repo) |
| `powerops-dcim-infra` | SQL Server for local use, database login setup |
| `powerops-dcim-images` | Container images for the API and web app (planned, not built yet) |

Keep the three folders side by side. The scripts here read the local passwords from the infra repo.

## Run it

You need Docker Desktop, the .NET 10 SDK and Node 22. On Apple Silicon, SQL Server runs under x86-64 emulation.

1. In `powerops-dcim-infra`: `./scripts/up.sh` starts SQL Server and generates local passwords.
2. In this repo: `./scripts/migrate.sh` creates the schema and demo data. It is safe to run again, and also fills the telemetry gap left while the app was off.
3. `./scripts/api.sh` serves the API on http://127.0.0.1:5080.
4. In `src/powerops-web`: `npm ci`, then `npm run dev`. Open http://127.0.0.1:5173.

The API description is at http://127.0.0.1:5080/openapi/v1.json. Health checks are `/health/live` and `/health/ready`.

## Demo users

Pick one in the top bar. There are no passwords, because this sign-in is for development only. The API refuses to start outside Development.

| User | Role | Sites |
|---|---|---|
| admin | Administrator | Both |
| planner | Capacity planner | Both |
| operator.ottawa | Operator | Ottawa |
| viewer.west | Viewer | West |

## Test it

`./scripts/test.sh` runs the unit, SQL Server integration and frontend suites together. The integration tests create a temporary database and delete it afterwards.

## Known limits

- Phases 0 to 2 are built. RabbitMQ, a separate worker and container images are not. See [BUILD_STATUS.md](BUILD_STATUS.md).
- Capacity checks cover space, power with one feed lost, cooling and weight, using synthetic ratings. They are a planning aid, not an engineering or safety certification.
- Live updates work with one API instance. More would need a SignalR backplane.
- Sent outbox messages are kept forever.
- Demo sign-in trusts a header. Production needs OIDC.
- Raw telemetry is kept forever, about 415,000 rows a day while the simulator runs. There is no retention or rollup.
- Pausing the simulator affects only the running process and resets on restart.
- Alert thresholds are invented for the demo and are not safety limits.

## Troubleshooting

- **"Missing .env"**: run `./scripts/up.sh` in the infra repo.
- **API not responding in the browser**: check that `./scripts/api.sh` is running and `/health/ready` answers.
- **PUE says Incomplete**: the app was off for part of the period. Run `./scripts/migrate.sh` to fill the gap.
- **Docker commands hang**: restart Docker Desktop.

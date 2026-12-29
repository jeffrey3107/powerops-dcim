# PowerOps DCIM

A personal proof of concept for managing simulated data center infrastructure: power, capacity, telemetry freshness and alerts. All data is synthetic. It connects to no real equipment and was not built for or by any employer.

![Overview](docs/images/overview.jpg)
![Alerts](docs/images/alerts.jpg)
![Rack reservation refused by the power limit](docs/images/rack-reservation.jpg)
![Power path](docs/images/power-path.jpg)
![Capacity forecast](docs/images/forecast.jpg)

## Repositories

| Repo | Holds |
|---|---|
| **powerops-dcim** (this one) | The API, web app, tests and docs |
| [aws-terraform-public](https://github.com/jeffrey3107/aws-terraform-public/tree/main/powerops-dcim) | Shared by all projects. The `powerops-dcim` folder has SQL Server, RabbitMQ and the Compose file for the whole app |
| [aws-images](https://github.com/jeffrey3107/aws-images/tree/main/powerops-dcim) | Shared by all projects. The `powerops-dcim` folder has the Dockerfiles for the API, worker and web app |

Clone the three side by side. The scripts read the local passwords from the infrastructure folder.

## Run it in containers

You only need Docker Desktop. On Apple Silicon, SQL Server runs under x86-64 emulation.

1. In `aws-images/powerops-dcim`: `./build.sh`
2. In `aws-terraform-public/powerops-dcim`: `./scripts/up-app.sh`, then open http://127.0.0.1:8080

## Run it from source

You also need the .NET 10 SDK and Node 22.22.2 or a later version 22. If the containers are running, stop them first: in `aws-terraform-public/powerops-dcim`, `docker compose --profile app stop`. Without `--profile app`, the API, worker and web app keep running.

1. In `aws-terraform-public/powerops-dcim`: `./scripts/up.sh` starts SQL Server and RabbitMQ and generates local passwords.
2. In this repo: `./scripts/migrate.sh` creates the schema and demo data. It is safe to run again, and also fills the telemetry gap left while the app was off.
3. `./scripts/api.sh` serves the API on http://127.0.0.1:5080.
4. `./scripts/worker.sh` processes telemetry, in a second terminal.
5. In `src/powerops-web`: `npm ci`, then `npm run dev`. Open http://127.0.0.1:5173.

To run without RabbitMQ or the worker, use `POWEROPS_NO_BROKER=1 ./scripts/api.sh`.

The API description is at http://127.0.0.1:5080/openapi/v1.json. The API and worker both answer `/health/live` and `/health/ready`.

## Demo users

Pick one in the top bar. There are no passwords, because this sign-in is for development only. The API refuses to start outside Development.

| User | Role | Sites |
|---|---|---|
| admin | Administrator | Both |
| planner | Capacity planner | Both |
| operator.ottawa | Operator | Ottawa |
| viewer.west | Viewer | West |

## Test it

| Command | What it does |
|---|---|
| `./scripts/test.sh` | Unit, SQL Server and RabbitMQ integration, and web tests |
| `./scripts/e2e.sh` | Browser tests with the installed Google Chrome, including accessibility rules on every page |
| `./scripts/load.sh` | A short load experiment |

All of them use temporary databases and queues, and remove them afterwards. Run the last two one at a time, because they share ports.

## Known limits

- See [BUILD_STATUS.md](BUILD_STATUS.md) for what is not finished.
- Capacity checks cover space, power with one feed lost, cooling and weight, using synthetic ratings. They are a planning aid, not an engineering or safety certification.
- Tickets go to a simulated system in the same database, and the Modbus, SNMP and BACnet adapters open no connections.
- The capacity forecast is a straight line, and 90 days of its demo history are made up.
- One worker reads at a time, to keep readings in order. More workers add safety, not speed.
- Live updates are designed for several API instances but were only run with one.
- Restarting the API loses readings it had not yet delivered to the broker.
- Sent outbox messages are kept forever.
- Demo sign-in trusts a header. Production needs OIDC.
- Raw telemetry is kept forever, about 415,000 rows a day while the simulator runs. There is no retention or rollup.
- Pausing the simulator affects only the running process and resets on restart.
- Alert thresholds are invented for the demo and are not safety limits.

## Troubleshooting

- **"Missing .env"**: run `./scripts/up.sh` in `aws-terraform-public/powerops-dcim`.
- **No new readings**: check that the worker is running. Demo controls shows the queue.
- **API not responding in the browser**: check that `./scripts/api.sh` is running and `/health/ready` answers.
- **PUE says Incomplete**: the app was off for part of the period. Run `./scripts/migrate.sh` to fill the gap.
- **Docker commands hang**: restart Docker Desktop.

# Build status

**2026-12-29: Phases 0 to 3 are complete. The CI workflow has never run, because the repos are not on GitHub.** Host: Apple M4, macOS 15.6, .NET SDK 10.0.405, Node 22.14, SQL Server 2022 under x86-64 emulation, RabbitMQ 4.2.

## Verified

| Check | Result |
|---|---|
| `scripts/test.sh` | Unit 39 passed, integration 52 passed, web 13 passed. None failed or skipped |
| Broker tests, repeated | 6 clean runs in a row, after fixing a fault in the test proxy that made them fail at times |
| Safeguards removed in scratch copies | Early acknowledgement, dropped rounds and counting outages as attempts are each caught by the broker tests |
| `up-app.sh` | All containers healthy, app on port 8080 |
| Live drill: RabbitMQ stopped 16 s, worker killed, SQL Server stopped 10 s | 23 sensors, 391 readings, 0 missed rounds, 0 unsent messages |
| `scripts/e2e.sh` | 4 of 4 passed |
| `actionlint` on the CI workflow | No problems. This checks the file, not a real run |
| `dotnet list package --vulnerable`, `npm audit` | No known vulnerabilities |

## Load experiment

`scripts/load.sh`, one run on this laptop with SQL Server under emulation. It describes this computer, not production.

| Load | Per second | p50 | p95 | Errors |
|---|---|---|---|---|
| Page reads, 1 at once | 197 | 4.6 ms | 7.0 ms | 0 |
| Page reads, 10 at once | 1,127 | 8.4 ms | 13.0 ms | 0 |
| Page reads, 50 at once | 1,860 | 24.6 ms | 39.3 ms | 0 |
| Reservations, 20 at once at one site | 169 | 90.9 ms | 216.3 ms | 0, and no overlaps |
| Telemetry backlog of 5,000, one worker | 321 | | | 0, all stored |

## Not finished

- **CI workflow:** written and checked for mistakes, but not run on GitHub yet.
- Asset create and edit, and turning a reservation into installed equipment.
- Cleanup of old telemetry and sent outbox messages.

## Acceptance criteria

| Done | Criteria |
|---|---|
| Yes | A02 to A17 |
| Partly | A01: the steps work here but were not tried from a fresh clone |
| Yours | A18: explaining and changing the code yourself |

For A13, tenant separation is tested by calling the use cases with a second tenant's site. All demo users belong to one tenant.

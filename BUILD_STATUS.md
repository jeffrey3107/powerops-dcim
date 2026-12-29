# Build status

**2026-12-29: Phases 0 to 4 are complete. The [CI workflow](https://github.com/jeffrey3107/powerops-dcim/actions/runs/52575972322) passed on GitHub, including the browser tests.** Host: Apple M4, macOS 15.6, .NET SDK 10.0.405, Node 22.14, SQL Server 2022 under x86-64 emulation, RabbitMQ 4.2.

## Verified

| Check | Result |
|---|---|
| `scripts/test.sh` | Unit 51 passed, integration 60 passed, web 19 passed. None failed or skipped |
| Broker tests, repeated (Phase 3) | 6 clean runs in a row, after fixing a fault in the test proxy that made them fail at times |
| Safeguards removed in scratch copies | Early acknowledgement, dropped rounds and counting outages as attempts are each caught by the broker tests. A ticket reference that changes on each try is caught by the lost-reply test |
| README steps from fresh clones, on the same Mac | The app started from an empty database in containers, from source, and from source without RabbitMQ. `scripts/test.sh` also passed from a fresh clone |
| `up-app.sh` | All containers healthy, app on port 8080 |
| Older demo database | Upgraded in place. Existing sensors got a protocol and the active alert got a ticket |
| Live drill (Phase 3): RabbitMQ stopped 16 s, worker killed, SQL Server stopped 10 s | 23 sensors, 391 readings, 0 missed rounds, 0 unsent messages |
| `scripts/e2e.sh` | 8 of 8 passed. Three of them check every page against the axe accessibility rules: light, dark and phone width |
| First download | App script 131 kB compressed, down from 822 kB in one uncompressed file. Pages with charts fetch about 120 kB more |
| `actionlint` on the CI workflow | No problems. This checks the file, not a real run |
| `dotnet list package --vulnerable`, `npm audit` | No known vulnerabilities |

## Load experiment

`scripts/load.sh`, on this laptop with SQL Server under emulation. It describes this computer, not production.

The Phase 3 and Phase 4 code were run one after the other on the same afternoon. Adding Phase 4 made no clear difference.

| Load | Phase 3 per second | Phase 4 per second | Phase 4 p95 | Errors |
|---|---|---|---|---|
| Page reads, 1 at once | 101 | 105 | 12.6 ms | 0 |
| Page reads, 10 at once | 658 | 701 | 21.9 ms | 0 |
| Page reads, 50 at once | 1,250 | 1,216 | 63.2 ms | 0 |
| Reservations, 20 at once at one site | 92 | 96 | 366.8 ms | 0, and no overlaps |
| Telemetry backlog of 5,000, one worker | 176 | 181 | | 0, all stored |

An earlier run of the Phase 3 code, with less running on the laptop, was up to twice as fast: 1,860 page reads and 321 readings a second. Compare runs only when they are done together.

## Not finished

- Asset create and edit, and turning a reservation into installed equipment.
- Accessibility was checked by automated rules and keyboard focus tests, not with a screen reader.
- Cleanup of old telemetry and sent outbox messages.

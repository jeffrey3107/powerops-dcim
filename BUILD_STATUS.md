# Build status

**2026-12-29: Phases 0, 1 and 2 are complete.** Host: Apple M4, macOS 15.6, .NET SDK 10.0.405, Node 22.14, SQL Server 2022 under x86-64 emulation.

## Verified

| Command | Result |
|---|---|
| `scripts/migrate.sh` on the existing Phase 1 database | Upgraded, demo data kept |
| `scripts/test.sh` | Unit 39 passed, integration 44 passed, frontend 11 passed. None failed or skipped |
| Reservation tests with the site lock removed, in a scratch copy | 4 of 8 failed, including both race tests, so they do detect a missing lock |
| `npx vite build` | Built. One bundle is over 500 kB, which is a warning only |
| `dotnet list package --vulnerable`, `npm audit` | No known vulnerabilities |
| Reservation in a browser | 2.1 kW refused with the limiting feed named, 0.5 kW reserved, then cancelled |
| Another user's booking | Appeared on an open page in 1.9 s without a reload |
| API stopped and restarted with a page open | Page kept its data, showed Reconnecting, then recovered by itself |

## Acceptance criteria

| Done | Criteria |
|---|---|
| Yes | A02 to A14, A16, A17 |
| Partly | A01: the steps work here but were not tried from a fresh clone |
| No | A15 (broker, Phase 3) |
| Yours | A18: explaining and changing the code yourself |

For A13, tenant separation is tested by calling the use cases with a second tenant's site. All demo users belong to one tenant.

## Not built

- **Phase 3:** RabbitMQ, separate worker, container images, CI, Playwright tests, load test.
- Asset create and edit, and turning a reservation into installed equipment.
- Cleanup of old telemetry and sent outbox messages.

## Unresolved errors

None known.

## Next

Phase 3. RabbitMQ was left for later on purpose. The container images and RabbitMQ need new image downloads.

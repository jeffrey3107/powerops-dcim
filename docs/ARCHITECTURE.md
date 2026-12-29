# Architecture

A modular monolith with a background collector in the same process. Solid parts exist. Dashed parts are planned.

```mermaid
flowchart LR
  UI[React app] -->|HTTP| API[ASP.NET Core API]
  SIM[SimulatedCollector] --> ING[TelemetryIngestion]
  API --> Q[Queries]
  API --> AL[AlertService]
  API --> RS[ReservationService]
  Q --> DB[(SQL Server)]
  AL --> DB
  RS --> DB
  ING --> DB
  DB --> OUT[OutboxDispatcher]
  OUT --> HUB[SignalR hub]
  SIM -->|telemetry tick| HUB
  HUB -->|something changed| UI
  MQ[RabbitMQ and worker] -.-> ING
```

Dependencies point inwards: `Domain` ← `Application` ← `Infrastructure` ← `Api`. Domain has the rules and no dependencies. Application has the use cases. Infrastructure has EF Core mapping, seeding and the collector.

## One reading, start to finish

```mermaid
sequenceDiagram
  participant C as SimulatedCollector
  participant I as TelemetryIngestion
  participant D as SQL Server
  participant U as React
  C->>I: Reading (event id, sensor, time, value)
  I->>D: Begin, lock the sensor row
  I->>I: Validate, check for a duplicate
  I->>D: Save sample, latest value, alert state
  I->>D: Commit
  C->>U: SignalR message after each round
  U->>D: Fetch current data, through the API
```

Everything between begin and commit succeeds or fails together, including the outbox message when an alert opens or recovers. RabbitMQ would later call the same `IngestAsync`.

## One reservation, start to finish

```mermaid
sequenceDiagram
  participant P as Planner
  participant R as ReservationService
  participant D as SQL Server
  participant O as OutboxDispatcher
  participant B as Other browsers
  P->>R: Request with an Idempotency-Key
  R->>D: Begin, lock the site row
  R->>D: Same key before? Return the first result
  R->>D: Release expired bookings
  R->>R: Check space, power, cooling, weight
  R->>D: Save booking, audit record and outbox message
  R->>D: Commit
  O->>D: Read unsent messages
  O->>B: Rack changed, fetch again
```

## Trust boundaries

- **Browser to API:** every route needs a signed-in user except health, OpenAPI and the demo user list. Site access is checked on the server from the user's claims. Another site's data returns 404, so its existence is not revealed.
- **Live updates:** a browser asks to watch a site and the hub applies the same `SiteScope` check. The hub accepts its token in the query string, because browsers cannot set headers on a WebSocket. API routes do not.
- **API to database:** the API's login can read and write rows but cannot change the schema. Migrations use a separate admin login that `scripts/api.sh` removes from the API's environment.
- **Network:** SQL Server, the API and the web app all listen on loopback only.

## Scaling estimate

24 sensors every 5 seconds is about 5 writes a second. 5,000 devices with 10 metrics each every 30 seconds would be about 1,700 a second. One transaction per reading would not be suitable at that rate. The changes would be: a broker partitioned by sensor, batched writes, a time-series store with rollups, and SQL Server kept for inventory, latest values and alerts. These are calculations, not load test results.

# Architecture

A modular monolith with one background worker. Both run the same `Application` and `Infrastructure` code.

```mermaid
flowchart LR
  UI[React app] -->|HTTP| API[ASP.NET Core API]
  API --> DB[(SQL Server)]
  SIM[SimulatedCollector] -->|confirmed publish| Q[[telemetry.readings]]
  Q -->|ack after commit| W[Worker: TelemetryConsumer]
  W --> ING[TelemetryIngestion] --> DB
  W -->|cannot be used| DLQ[[dead-letters]]
  DLQ -->|administrator replays| Q
  DB --> OUT[Worker: OutboxDispatcher]
  OUT --> LIVE{{live fanout}}
  DB --> TIC[Worker: TicketWorker] -->|same reference on every retry| ITSM[Simulated ticketing system]
  LIVE --> REL[API: LiveRelay] --> HUB[SignalR hub] -->|something changed| UI
```

The collector runs inside the API process, because it is a demo tool with a pause button there. A real one would run at each site.

Dependencies point inwards: `Domain` ← `Application` ← `Infrastructure` ← `Api` and `Worker`. Domain has the rules and no dependencies. Application has the use cases. Infrastructure has EF Core, RabbitMQ and the background services.

## One reading, start to finish

```mermaid
sequenceDiagram
  participant C as SimulatedCollector
  participant Q as RabbitMQ
  participant W as TelemetryConsumer
  participant D as SQL Server
  participant U as Browser
  C->>Q: Reading (event id, sensor, time, value)
  Q-->>C: Confirmed, so forget it
  Q->>W: Deliver
  W->>D: Begin, lock the sensor row
  W->>W: Validate, check for a duplicate
  W->>D: Save sample, latest value, alert state, outbox
  W->>D: Commit
  W-->>Q: Acknowledge
  W->>U: Something changed, through the live exchange and SignalR
  U->>D: Fetch current data, through the API
```

## What happens when something fails

| Failure | Result |
|---|---|
| RabbitMQ is down | The collector holds readings and the outbox waits. Pages load and browsers poll |
| Worker crashes | Unacknowledged readings are delivered again. Repeats are recognised |
| SQL Server is down | The worker holds its reading and retries. The queue grows |
| Ticketing system is down or loses a reply | Retried after 2 s, then up to 5 min apart, with the same reference. Alerts are not affected |
| One device protocol fails | The other protocols are still read. Its sensors turn stale |
| Invalid reading | Set aside with a reason. The rest continue |
| API restarts | Readings it had not delivered yet are lost, because that buffer is in memory |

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

## Device protocols

`IDeviceAdapter` is the edge of the system. Each adapter reads one protocol and returns values in standard units, so the queue, alerts and pages know nothing about protocols. The three here are simulated. They encode a value as the device would and decode it again, but open no connections.

| Protocol | Used for | Encoding |
|---|---|---|
| Modbus | Site meters | Watts, signed 32-bit, in two registers with the high word first |
| SNMP | PDU and rack power | Whole watts |
| BACnet | Temperature | 32-bit float. "Not a number" is refused |

## Trust boundaries

- **Browser to API:** every route needs a signed-in user except health, OpenAPI and the demo user list. Site access is checked on the server from the user's claims. Another site's data returns 404, so its existence is not revealed.
- **Live updates:** a browser asks to watch a site and the hub applies the same `SiteScope` check. The hub accepts its token in the query string, because browsers cannot set headers on a WebSocket. API routes do not.
- **API to database:** the API's login can read and write rows but cannot change the schema. Migrations use a separate admin login that `scripts/api.sh` removes from the API's environment.
- **Network:** SQL Server, the API and the web app all listen on loopback only.

## Scaling estimate

24 sensors every 5 seconds is about 5 writes a second. One worker stored **181 to 321 readings a second** in load experiments, on a laptop with SQL Server under emulation. The spread came from how busy the laptop was.

5,000 devices with 10 metrics every 30 seconds would be about 1,700 a second, five to nine times more. The changes would be: queues split by sensor with a worker for each, batched writes, a time-series store with rollups, and SQL Server kept for inventory, latest values and alerts. The 1,700 is a calculation, not a test.

# Data model

```mermaid
erDiagram
  TENANT ||--o{ SITE : owns
  SITE ||--o{ ROOM : has
  ROOM ||--o{ RACK : has
  RACK ||--o{ PLACEMENT : holds
  ASSET ||--o| PLACEMENT : "is placed by"
  RACK_RESERVATION |o--o| PLACEMENT : "holds space with"
  SITE ||--o{ OUTBOX_MESSAGE : announces
  SITE ||--o{ POWER_NODE : has
  POWER_NODE ||--o{ POWER_CONNECTION : feeds
  SITE ||--o{ SENSOR : has
  SENSOR ||--o{ TELEMETRY_SAMPLE : records
  SENSOR ||--o| LATEST_MEASUREMENT : "current value"
  SENSOR ||--o{ ALERT : raises
  ALERT_RULE ||--o{ ALERT : defines
  ALERT ||--o{ ALERT_EVENT : history
  ALERT ||--o| TICKET : "is tracked by"
  SITE ||--o{ CAPACITY_DAY : "records daily"
  SITE ||--o{ AUDIT_RECORD : logs
```

Times are UTC. Power, energy inputs, temperature and weight use `decimal(12,3)`. The mapping is in `PowerOpsDb.OnModelCreating`.

## Rules the database enforces

| Rule | How |
|---|---|
| An event is stored once | Primary key on `TelemetrySamples.EventId` |
| One active alert per sensor and rule | `UX_Alert_ActiveFingerprint`, filtered to alerts that have not recovered |
| One facility meter and one IT meter per site | `UX_Sensor_SiteMeter`, a filtered unique index |
| Asset ids are unique within a site | Unique `(SiteId, ExternalId)`, also used for paging |
| Reset level is below the threshold | `CK_AlertRule_Policy` |
| Nothing is deleted by cascade | Every foreign key restricts deletes |
| One ticket per alert | The alert id is the primary key of `Tickets` |
| One capacity record per site and day | Primary key `(SiteId, Day)` |
| A retry cannot book twice | Unique `(SiteId, RequestedBy, IdempotencyKey)` on reservations |

**Enforced by the application, not the database:** overlapping placements. The unique `(RackId, StartU)` index only stops two devices starting at the same U. `ReservationService` does the full check while it holds the site lock, so anything else that writes placements must take that lock too.

## Reservations

`RackReservation` is the lasting record. The `Placement` with the same id holds the space and is deleted when the reservation is cancelled or expires. Expired bookings are ignored by reads at once, and released by the next booking in that site or by a 30-second sweep.

## Pretend outside system

`SimulatedTickets` and `SimulatedTicketSystem` stand in for a ticketing product. PowerOps never reads them for its own decisions, only through `ITicketSystem`.

## Main index

`TelemetrySamples` is clustered on `(SensorId, ObservedAtUtc)`, because every read asks for one sensor over a time range. The random event id is a nonclustered key, so it does not scatter the rows.

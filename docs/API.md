# API

Base path `/api/v1`. Send `X-Demo-User: admin` (development only). The full schema is at `/openapi/v1.json`.

| Method | Path | Notes |
|---|---|---|
| GET | `/sites` | Sites the user may see |
| GET | `/sites/{id}/overview?from=&to=` | Current power, energy, PUE, headroom, alerts, freshness |
| GET | `/sites/{id}/energy?from=&to=` | Energy totals and chart points. Missing data is `null` |
| GET | `/sites/{id}/racks?page=&pageSize=` | Space and power per rack |
| GET | `/sites/{id}/power-topology` | Design load per node, normally and with each feed lost. `null` means no supply |
| GET | `/sites/{id}/capacity-forecast` | Design load per day for 90 days, and the projected line. `trend` is `null` with under 14 days |
| GET | `/racks/{id}` | Placements and capacity |
| GET | `/racks/{id}/capacity` | Capacity only |
| POST | `/racks/{id}/reservations` | Capacity planner or administrator. Needs an `Idempotency-Key` header |
| DELETE | `/reservations/{id}` | Capacity planner or administrator. 204 when cancelled |
| GET | `/sites/{id}/sensors` | Latest value and freshness |
| GET | `/sensors/{id}/telemetry?from=&to=&resolution=` | At most 24 hours and 1,500 points |
| GET | `/assets?siteId=&cursor=&limit=&search=&type=&status=` | Pass `nextCursor` back as `cursor` |
| GET | `/alerts?siteId=&status=&severity=&page=&pageSize=` | Newest first. `ticket` has the number, state and last error, or is `null` for alerts from before ticketing |
| GET | `/alerts/{id}/events` | History |
| POST | `/alerts/{id}/acknowledgements` | Operator or administrator. Body `{"reason": "..."}` |
| GET | `/audit?siteId=&action=&page=&pageSize=` | Administrator. `action` matches the start, such as `reservation` |
| GET | `/demo/users` | Demo identities. No sign-in needed |
| POST | `/demo/scenarios` | Administrator. Body `{"sensorId": "...", "scenario": "Breach"}`. Also `Recover`, `Stale`, `Replay` |
| GET, PUT | `/demo/simulator` | Administrator. `{"paused": true}` |
| GET, PUT | `/demo/ticket-system` | Administrator. `{"mode": "Down"}`. Also `Working`, `LosesReplies` |

`from` and `to` default to the last 4 hours. Page sizes go up to 100.

## Reserving space

```json
{ "name": "gpu-node-01", "type": "Server", "startU": 35, "heightU": 1, "ratedPowerKw": 0.5, "weightKg": 20, "holdDays": 14, "reason": "Growth" }
```

201 means it was created. Sending the same request with the same key again returns 200 and the first result. The same key with a different request is a 409.

## Live updates

Connect a SignalR client to `/hubs/live` and call `WatchSite(siteId)`. The hub sends `changed` with `type`, `siteId`, `resource` and `atUtc`. It carries no measurements, so fetch the data from the API. Call `WatchSite` again after reconnecting.

## Errors

All errors are Problem Details with a `correlationId`, which is also in the `X-Correlation-Id` header and the logs.

| Status | Meaning |
|---|---|
| 400 | Invalid input. `errors` names the field |
| 401 | Not signed in |
| 403 | Signed in, but the role does not allow it |
| 404 | Missing, or in a site the user cannot see |
| 409 | The change conflicts with current state: an alert that is not open, a slot that is taken, or a power, cooling or weight limit. `detail` says which |

```json
{ "title": "Conflict", "status": 409, "detail": "Only an open alert can be acknowledged. This one is acknowledged.", "correlationId": "..." }
```

## Telemetry queue (administrator, demo mode)

| Method | Path | Result |
|---|---|---|
| GET | `/api/v1/demo/pipeline` | Waiting readings, workers, and the first five set aside with reasons |
| POST | `/api/v1/demo/pipeline/invalid-reading` | 204. Sends a reading from a sensor that does not exist |
| POST | `/api/v1/demo/pipeline/replay` | `{ "moved": 1 }`. Sends set-aside readings through the queue again |

The two POST routes return 503 when RabbitMQ is down, and 409 when the app runs without it.

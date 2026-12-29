# 8. Tickets by reference, and a straight-line forecast

**Tickets.** Each alert gets a `Ticket` row in the same transaction. The worker then calls `ITicketSystem` and retries until it answers, with the alert id as the reference. A lost reply is therefore harmless, provided the outside system returns the existing ticket for a known reference.

- The call never happens inside alert processing, so a ticketing outage cannot delay an alert.
- A 30-second lease stops two workers doing the same ticket. If they still overlap, the reference keeps it to one.
- It never gives up. The page shows the last error and the number of tries.

**Forecast.** A least-squares line through 90 daily records, extended to usable capacity. It is easy to explain and check. Seasonal or machine-learned models would need far more real history than this demo has.

**Cost:** the line assumes past growth continues, and its date range is narrower than the real uncertainty. The page says so.

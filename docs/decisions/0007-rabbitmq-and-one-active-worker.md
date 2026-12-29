# 7. RabbitMQ with one active worker

Readings go from the collector to a durable RabbitMQ queue. A separate worker calls the same `TelemetryIngestion.IngestAsync` as before, so no rule was copied.

- **Safe to send:** the collector removes a round only after the broker confirms it. It holds up to 10 minutes.
- **Safe to process:** the worker acknowledges only after the SQL transaction commits. A crash in between delivers the reading again, and the event id makes the repeat harmless. This is at-least-once delivery with effects that happen once. It is not exactly-once delivery.
- **Order:** alerts count consecutive readings, so order matters. The queue allows one active consumer. A second worker stands by and takes over.
- **Failures:** an invalid reading goes to the dead letter queue with a reason. Other errors get 5 attempts. A database outage does not use up attempts, because it is not the reading's fault.
- **Live updates:** the worker publishes to a fanout exchange and every API instance has its own queue on it. No SignalR backplane is needed. If an API loses the broker, it tells its browsers to poll.

**Cost:** a second worker adds safety, not speed. More speed would need one queue per group of sensors, which keeps the order within each sensor.

**Without a broker:** leave `RabbitMq:Host` empty and the API does all of this in one process. Most tests run that way.

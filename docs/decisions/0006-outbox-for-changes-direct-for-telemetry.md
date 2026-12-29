# 6. Outbox for changes, direct messages for telemetry

Alert and reservation messages are saved in the same transaction as the change, then sent by `OutboxDispatcher`. A crash cannot lose one. It can send one twice, which is harmless because a message only tells the browser what to fetch again.

Telemetry sends one message per site per collection round, straight to SignalR. If it is lost, the next round replaces it 5 seconds later, so storing it would add rows for no benefit.

While connected, the browser polls once a minute as a safety net. When the connection drops, it goes back to every 5 seconds. This replaces decision 4.

**Limits:** a message is dropped from retries after 10 attempts, and sent rows are not cleaned up yet. Decision 7 moved the sending to the worker and covers more than one API instance. Waiting for the broker does not count as an attempt.

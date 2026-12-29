# 4. Polling before SignalR and an outbox

Replaced by decision 6 in Phase 2.

Phase 1 refreshes every 5 seconds, which matches how often the simulator reports. SignalR will send "something changed" and the browser will fetch as it does today, so this work is kept. The outbox arrives with it, because nothing would read one now.

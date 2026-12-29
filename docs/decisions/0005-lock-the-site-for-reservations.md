# 5. Reservations lock the site, not the rack

Two requests for the same empty slot have no existing row to conflict on, so a row version cannot stop them. A lock has to be taken before checking.

A rack lock would protect the slot. It would not protect the UPS and PDU that racks share: two bookings in different racks could each fit alone and overload the UPS together. So `ReserveAsync` takes an update lock on the site row, then checks space, power, cooling and weight, then saves.

**Cost:** bookings within one site run one at a time. That is fine for people planning equipment. Reads and telemetry are not blocked.

**Evidence:** with the lock removed, `Ten_requests_for_the_same_slot_at_once_give_one_reservation` and `Two_racks_cannot_both_take_the_last_of_a_shared_ups` both fail.

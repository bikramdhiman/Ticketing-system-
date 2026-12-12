# Day 3: holding seats

## Run it
Start the servers, then run the two services in separate terminals:
```powershell
./scripts/start-infra.ps1
```
```powershell
dotnet run --project src/Services/EventCatalog
```
```powershell
dotnet run --project src/Services/Booking
```
Hold the first VIP seat (run it twice: the second try is refused with 409):
```powershell
$show = '22222222-0000-0000-0000-000000000001'; $seat = (Invoke-RestMethod "http://localhost:5002/events/$show/seats").sections[0].seats[0].seatId; Invoke-RestMethod -Method Post http://localhost:5003/bookings -Headers @{'X-Customer-Id'='asha'} -ContentType 'application/json' -Body (@{eventId=$show; seatIds=@($seat)} | ConvertTo-Json)
```

## Follow a booking
Read [HoldSeats.cs](../../src/Services/Booking/Features/HoldSeats.cs) top to bottom:
1. Ask EventCatalog which seats exist and what they cost.
2. Build a `Reservation` (rules: 1 to 6 seats, no duplicates).
3. Claim the seats in Redis, all or none, for 10 minutes.
4. Save to SQL. If that fails, release the claim.

## Concepts

**Distributed lock with TTL** ([SeatHolds.cs](../../src/Services/Booking/Infrastructure/SeatHolds.cs)).
Several copies of Booking may run, so a C# `lock` cannot protect a seat; the claim lives in Redis where all
copies see it. The TTL frees seats abandoned by a buyer or a crashed server.

**`SET NX`** means "set only if absent". For one seat that is enough. For several we use a **Lua script**,
so check-all-then-set-all happens as one step.

**Garnet catch:** Redis always runs a script as one step. Garnet does so only with `--lua-transaction-mode`,
which `start-infra.ps1` sets. Know your infrastructure's guarantees; do not assume them.

**Compare and delete.** Buyer A's hold expires, buyer B takes the seat, then A cancels. A plain `DEL` would
remove B's hold. The release script deletes only if the value is still A's reservation id.

**Optimistic concurrency (`RowVersion`).** No lock while a user thinks. Each update says "only if the row is
still the version I read"; otherwise EF throws `DbUpdateConcurrencyException` and we answer 409.
Pessimistic locking would hold database locks and queue buyers up.

**The write side of CQRS.** `HoldSeatsCommand` and `CancelReservationCommand` go through the `Reservation`
aggregate. Queries just read.

**Price snapshot.** Booking asks the catalog over HTTP and copies the price into the reservation.

| Option | Good | Bad |
|---|---|---|
| Call the catalog (chosen) | Simple, always current | Catalog down means no booking (we return 503) |
| Own copy fed by events | Booking works alone | More moving parts, copy can be stale |

## What this does NOT protect yet
- A hold can expire while a payment is running, and a second buyer can then hold the seat. **The Redis hold
  is not a guarantee.** The unique index on issued tickets (Day 6) is.
- Nothing marks old reservations as expired; the saga timeout does that (Day 6).
- Domain events are recorded but not published (added on Day 4).
- `X-Customer-Id` is fake identity until the JWT (Day 7).

## Retrying a booking (added after Day 6)

If the answer to `POST /bookings` is lost, the buyer's retry used to get 409 from their own hold, while the first
booking went on to take payment. Now the client sends an `Idempotency-Key` header: a new value each time the buyer
presses Book, the same value when that press is retried.

| The request | The answer |
|---|---|
| Key not seen before | book as usual, and store the key on the reservation |
| Same key, same event and seats | the same reservation, as it is now (it may be `Confirmed` or `Cancelled`) |
| Same key, different event or seats | 422 `request.key_reused` |
| Same key while the first is still running | 409 `request.in_progress`: try again |
| No key | works as before, with no protection |

Two things keep it correct. A short Redis marker stops a double click from competing with itself, and a unique index
on `(CustomerId, IdempotencyKey)` makes two reservations for one key impossible even if the marker is lost.
A refused booking is not stored, so retrying it tries again.

*Interview point:* the key names what the buyer meant to do. After a cancellation or a declined card, booking again is
a new intention and needs a new key; after a timeout the result is unknown, so the key stays the same.

## Interview questions
- *Why not just use a database lock?* It would be held for the whole checkout, minutes long.
- *What if Redis restarts and loses the holds?* Two buyers could reach payment; the SQL constraint still
  allows only one ticket and the other is refunded (from Day 6).
- *Is this Redlock?* No, a single Redis node. Redlock spreads a lock over several nodes and is debated;
  we do not rely on the lock for correctness anyway.

## Try this (about 1 hour)
1. Hold a seat, then look at it: set `HoldDuration` to `00:00:20`, book, wait, book again.
2. In `SeatHolds.cs` change `then return 0 end` to `then local x = 1 end`, run `dotnet test`, and read
   which test fails and why. Put it back.
3. Add `GET /bookings` listing the customer's own reservations, with a test.

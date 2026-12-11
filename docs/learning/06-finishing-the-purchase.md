# Day 6: finishing the purchase

Day 5 ended with money taken (or refused) and nobody listening. Now the saga finishes every purchase: it ends with
tickets, or with the seats free and no money kept.

## The saga

```
Started -> AwaitingPayment --paid--> IssuingTickets --issued--> Confirmed
              |                            |
              |                            +--rejected--> Refunding --> Refunded
              +--declined--> Declined
              +--cancelled--> Cancelled  --paid anyway--> Refunding --> Refunded
              +--timed out--> Expired    --paid anyway--> Refunding --> Refunded
```

A step that already happened cannot be rolled back like a database transaction, so it is undone by a new action:
**compensation**. Money taken for a ticket we cannot give is refunded.

## SQL has the last word

`Tickets` has a **unique index on (EventId, SeatId)**. Redis holds make clashes rare; this index makes a double
sale impossible. Redis can restart, a hold can expire mid-payment, two messages can race: the second insert fails.
The consumer is retried, sees the seat is sold, rejects its reservation and the saga refunds.

Because a sold seat no longer has a hold, `HoldSeats` also checks `Tickets` after winning the Redis hold.

## Who decides a late cancel?

Asha clicks cancel just as her payment succeeds. Both paths update the same reservation row. A reservation can leave
`Pending` only once, and `RowVersion` stops a stale save, so exactly one wins:

- cancel first: ticket issuing finds it closed, and she is refunded
- tickets first: the cancel gets 409

## Timeouts

A saga only wakes when a message arrives, so silence needs a watcher. `ExpirySweeper` runs every 5 seconds, finds
purchases still `AwaitingPayment` after `ExpiresAt` and publishes `BookingExpired`. Running it twice is harmless
because the saga ignores the repeat. The cost: expiry can be a few seconds late.

The alternative is a scheduled message, which RabbitMQ needs a plugin for.

## Webhooks

The provider calls `POST /webhooks/psp` with the result. It is the way to learn the truth when our own request got
no answer. Treat it as hostile input:

| Risk | Defence |
|---|---|
| Anyone can call the URL | HMAC signature over the raw body, compared in constant time |
| Sent twice | the provider's event id is the primary key of `WebhookReceipts` |
| Arrives while we still wait for the reply | only a `Pending` payment is settled; `RowVersion` catches the clash |

## A deadlock worth remembering

With MassTransit's default isolation level (repeatable read), the consumer waiting for the provider held a read
lock on the payment row. The webhook tried to update it, the consumer later tried too, and SQL Server killed one:
a **deadlock**. Retries hid it, so the final data was right and the first version of the test passed; it just took
several seconds longer. Read committed releases the read lock at once and leaves conflicts to `RowVersion`.

The lesson: a test that only checks the end state can miss a real problem. It now also checks how long it took.

## Limits

- Refunds that keep failing sit in `refund-payment_error`; nothing alerts anyone (observability is Day 7).
- A payment can stay `Pending` for ever if the provider never answers and sends no webhook. A real system asks the
  provider periodically (reconciliation).
- The webhook signature has no timestamp. Repeats are caught by the event id only.
- The seat map does not show sold seats yet.
- Buyers are not told the outcome yet (Day 7 adds email).

## Try this

Run the four services. Make the provider slow, book a seat, and cancel within three seconds:

```powershell
Invoke-RestMethod http://localhost:5006/behaviour -Method Put -ContentType application/json -Body '{"latencyMs":3000,"dropWebhookRate":1}'
```

Watch the booking become `Cancelled` and the payment `Refunded`, with four ledger lines. Then remove the unique
index from `BookingDbContext` in your head: which sequence of events would now sell one seat twice?

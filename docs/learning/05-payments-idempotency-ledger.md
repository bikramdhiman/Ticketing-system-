# Day 5: payments, idempotency and the ledger

Day 4 ended with a `RequestPayment` message waiting in a queue. The Payment service now takes it, charges the
buyer through a fake provider and records the money.

## The hard part: "did it go through?"

Payment asks the provider to charge Asha ₹16,000 and gets no answer. Either nothing happened, or the money was taken
and the reply was lost. The two look identical from outside.

- Giving up and saying "failed" may keep her money and give her no ticket.
- Simply trying again may charge her twice.

The answer is an **idempotency key**: a name for the *intention* ("pay for reservation 42"), sent with every attempt.
The provider remembers it and answers a repeat with the first result. Retrying becomes safe.

The key must come from something that stays the same across retries. `reservation-{id}` does; a fresh GUID per
attempt would look like the right code and charge twice.

## Flow

```
request-payment queue
  -> RequestPaymentConsumer   save a Pending payment + outbox "ChargePayment"        (one transaction)
charge-payment queue
  -> ChargePaymentConsumer    call the provider with the idempotency key
                              save status + two ledger lines + outbox event           (one transaction)
  -> PaymentSucceeded / PaymentFailed                                                 (the saga reads these on Day 6)
```

Why two steps? The first commits a record **before** any money can move. If the process dies during the call, there
is a `Pending` row saying "check this one". With a single step, a crash would leave a charge nobody wrote down.

A trade-off to know: the second step keeps a database transaction open while it waits for the provider. The 5 second
timeout limits that. Under heavy load you would claim the work first, call outside the transaction, then save.

## Three answers, not two

| Provider says | Payment becomes | Retry? |
|---|---|---|
| succeeded | `Succeeded`, ledger written | no |
| declined | `Failed` | no, the answer is final |
| error or timeout | stays `Pending` | yes, with the same key |

When the retries run out, the message moves to `charge-payment_error` and the payment stays `Pending`.
Never turn "I don't know" into "failed".

## Protection against doing it twice

| Layer | Stops |
|---|---|
| Inbox | the same message delivered again |
| Unique index on `Payments.ReservationId` | a different message about the same reservation |
| Status check (`Pending` only) | charging a settled payment |
| Idempotency key at the provider | a retry after a lost answer |
| Unique index on the ledger | booking the same charge twice |

## The ledger

Every movement of money is written as two equal lines:

| Account | Debit | Credit |
|---|---|---|
| provider_receivable (the provider owes us) | 16,000 | |
| ticket_sales | | 16,000 |

Lines are never edited or deleted. A refund (Day 6) adds two lines the other way round. If total debits ever differ
from total credits, something is wrong, and you can find it. Amounts are whole paise, so nothing is rounded.

## A bug found on the way

The 100-buyers test started failing now and then with a few 500 errors. Booking connected to Redis on its **first
request**, so 100 buyers hitting a freshly started service all blocked on that connect until some timed out.
It now connects at startup. The code had been there since Day 3; more tests running at once exposed it.

## Not done yet

- The saga does not listen for the result, so no tickets, release or refund (Day 6).
- No webhook (Day 6).
- A payment can still be taken for a reservation that was cancelled or has expired (Day 6 refunds it).
- Nothing moves messages out of the error queue.
- `POST /bookings` itself had no idempotency key; it has one now (see the [Day 3 note](03-seat-holds.md)).
- The fake provider keeps its records in memory.

## Try this

Start the infrastructure, then `dotnet run --project` for EventCatalog, Booking, Payment and FakePsp, each in its own
terminal. Make the provider lose its answers:

```powershell
Invoke-RestMethod http://localhost:5006/behaviour -Method Put -ContentType application/json -Body '{"lostResponseRate":1}'
```

Book a seat, then compare `http://localhost:5006/charges` with `GET /payments/{reservationId}` (send the same
sign-in token, see the [Day 7 note](07-gateway-identity-observability.md)). You should find one charge and a `Succeeded` payment. Also try `declineRate` and
`errorRate`. Then change the key in `ChargePaymentConsumer` to `Guid.NewGuid()` and run the tests: which one fails,
and why?

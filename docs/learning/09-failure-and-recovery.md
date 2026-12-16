# Day 9: when things break

Days 5 to 8 handled a bank that declines, replies late or loses its reply. Day 9 handles **our own** infrastructure
failing, and closes the biggest gap we admitted: a payment stuck `Pending` forever.

## Run it
```powershell
dotnet test --filter "FullyQualifiedName~OutageTests|FullyQualifiedName~ReconciliationTests"
```

## 1. Reconciliation: asking the bank what really happened
[PaymentReconciler.cs](../../src/Services/Payment/Infrastructure/PaymentReconciler.cs) wakes every 30 seconds and looks
for payments still `Pending` after 2 minutes. For each it asks the bank: "did you charge reference X?"

| The bank says | Meaning | We do |
|---|---|---|
| "Yes, succeeded or declined" | We missed the answer (reply lost, webhook lost, our save failed) | Record it, publish the result |
| "No such charge" | Our request never got through | Send the charge again (same idempotency key, so safe) |
| No answer or an error | We cannot tell | Do nothing, ask next time |

The last row matters most: **no answer is not "no charge"**. Treating it that way could charge twice.

It waits 2 minutes so it does not race the normal path (5 second timeout plus retries). If the normal path settles the
payment first, `RowVersion` refuses the reconciler's save and it moves on.

**Two scenarios in the tests**
1. The bank is down for the whole retry period, then comes back. The message is in the error queue, so only the
   reconciler can finish it. It finds no charge and sends it again.
2. The bank charges, then **our database fails** while saving the answer. Money is taken and nothing is recorded.
   The reconciler finds the charge and records it.

## 2. Redis down
Redis only holds seats briefly, but it is in the booking path. Before Day 9 a Redis outage meant slow requests and
500 errors.

- **Booking says 503 at once** ("seat holds unavailable"). The client library used to queue commands for 5 seconds
  while disconnected; it now fails fast. Without Redis nobody can be admitted safely, so refusing is correct.
- **Reading and cancelling still work.** A cancellation is saved in SQL. Releasing the hold is only clean-up, so if
  Redis is down it runs out by itself. Ticket issuing treats it the same way: the `Tickets` table guards sold seats.

The rule: **separate what must succeed (the SQL write) from clean-up that can be skipped (the Redis release)**.

## 3. A message that can never work
A message pointing at a payment that does not exist fails every retry, lands in the `_error` queue, and the next
purchase still goes through. One bad message must not block the queue behind it.

## 4. Acting out outages
We never stop the shared RabbitMQ or Redis: a running app or another test would suffer. Instead
[FaultProxy.cs](../../tests/IntegrationTests/FaultProxy.cs) sits in front of the real server and can be **cut** (drops
connections, refuses new ones) and **restored**. Database failure is acted out with an EF Core interceptor that fails
saves on demand.

**Broker test:** the broker disappears for 4 seconds in the middle of a payment. After it returns, the purchase ends
`Confirmed`: one ticket, one charge, two ledger lines. The outbox kept the messages in SQL until RabbitMQ was back.
Without the restore the same test fails, so the cut really does stop the flow.

## A bug found on the way
The Day 7 email consumer checked "already sent?" and only wrote the note **after** sending. Two copies of one message
arriving together could both pass the check and send two emails. It now writes a "sending" note first (only one copy can
write it), and a second copy waits and retries. It was found by a test that failed once in seven runs.

## Not done yet
- **No alert** when something sits in an error queue. Someone must look at RabbitMQ.
- The reconciler asks one payment at a time and has no limit on how often it re-asks a bank that stays down.
- A failed **refund** is not reconciled, only charges are.
- SQL Server and the saga's own outage paths are acted out with an interceptor, not by really stopping SQL Server.
- The bank is still a simulator.

## Interview questions
- *The bank charged but your server crashed before saving. How do you recover?* Reconciliation: ask the bank by
  reference, record what it says, resend only if it has no charge.
- *Why not retry forever instead?* A permanent failure would block the queue and hide the problem. Park it, then
  reconcile.
- *What does Booking do if Redis dies?* Refuse new bookings with 503, keep reading and cancelling, and never let a
  clean-up failure undo saved work.
- *How do you test an outage without stopping the server?* A proxy that can drop connections, and an interceptor that
  fails saves.

## Try this (about 1 hour)
1. Run the outage tests, then comment out `AddHostedService<PaymentReconciler>()` and read which tests fail.
2. Start the app, set the fake bank to `{"errorRate":1}`, book, wait 3 minutes, set it back to `{}`. Watch the log
   line "settled by reconciliation".

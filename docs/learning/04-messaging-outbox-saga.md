# Day 4: messages, outbox and the saga

## What happens now
```
POST /bookings
  one SQL transaction: Reservation + OutboxMessage (BookingStarted)
  outbox sender  -> RabbitMQ
  BookingSaga    -> saves its state, sends RequestPayment, state = AwaitingPayment
  RequestPayment -> waits in the "request-payment" queue until Payment exists (Day 5)
```

## Read the code in this order
1. [BookingMessages.cs](../../src/BuildingBlocks/Contracts/BookingMessages.cs): what crosses service boundaries.
2. [IntegrationMessages.cs](../../src/Services/Booking/Infrastructure/IntegrationMessages.cs): domain event to message.
3. [HoldSeats.cs](../../src/Services/Booking/Features/HoldSeats.cs): publish, then `SaveChanges`.
4. [Program.cs](../../src/Services/Booking/Program.cs): the MassTransit setup.
5. [BookingSaga.cs](../../src/Services/Booking/Sagas/BookingSaga.cs): the state machine.

## Concepts

**Synchronous or asynchronous.** Booking calls the catalog over HTTP because it needs the price now. It
sends a message about payment because that may take long, and Payment may be down.

**Event or command.** `BookingStarted` is an event: something happened, publish it to whoever cares.
`RequestPayment` is a command: one receiver must do it, so it is sent to a queue.

**Dual-write problem.** Saving to SQL and publishing to RabbitMQ cannot share a transaction. Crash between
them and either the booking or the message is lost.

**Outbox.** `Publish` only adds a row to the same `DbContext`. `SaveChanges` commits the booking and the
message together. A background service sends the row and deletes it, retrying while the broker is down.

**Inbox.** Delivery is *at least once*: the sender can crash after sending and before deleting the row, and
send again. The receiver records each message id and skips repeats.

**Domain event or integration message.** `ReservationCreated` is internal and free to change.
`BookingStarted` is a contract with other services, so change it only by adding fields.

**Saga.** A long process across services, with its state saved between messages. Ours is *orchestrated*:
one class decides the next step. In *choreography* each service reacts to events on its own; there is less
coupling to a centre, but no single place shows where a purchase stands.

**Order is not guaranteed.** `BookingCancelled` can arrive before `BookingStarted`. The saga accepts that:
it creates itself as `Cancelled` and ignores the late start, so no payment is requested.

## A testing lesson
MassTransit has an in-memory test harness. Added on top of this app, it replaced the SQL saga storage and
bypassed the outbox, so tests would have checked something we do not run. The tests use the real RabbitMQ
instead, each run in a temporary virtual host.

## What this does NOT do yet
- Nothing answers `RequestPayment`, so a saga stays in `AwaitingPayment` (Days 5 and 6).
- Cancelling does not withdraw a payment request already queued. Payment and the saga must handle that.
- No timeout: an abandoned saga is never closed (Day 6).
- No retry policy: a message whose handling fails goes to the `booking-state_error` queue (Day 6).

## Interview questions
- *Why an outbox?* To save the data and the intention to send in one transaction.
- *Does the outbox give exactly-once delivery?* No, at least once. The inbox makes the effect happen once.
- *Why a saga instead of a distributed transaction?* Two-phase commit locks resources across services and
  a bank API cannot take part in it. A saga commits step by step and compensates on failure.
- *Where is the saga state?* In the `BookingStates` table, so a restart loses nothing.

## Try this (about 1 hour)
Start the infrastructure, then EventCatalog and Booking, and book a seat as in Day 3 (pick another seat
with `.seats[1]`).

1. Look at the saga:
```powershell
sqlcmd -S '(localdb)\MSSQLLocalDB' -d TicketingBooking -Q "SELECT CorrelationId, CurrentState FROM BookingStates"
```
2. Open http://localhost:15672 (guest / guest), Queues: `request-payment` holds your payment request.
3. Stop the broker, book again, and count the waiting messages:
```powershell
. ./scripts/infra-common.ps1; & "$RabbitSbin\rabbitmqctl.bat" stop_app
```
```powershell
sqlcmd -S '(localdb)\MSSQLLocalDB' -d TicketingBooking -Q "SELECT MessageType FROM OutboxMessage WHERE OutboxId IS NOT NULL"
```
4. Start the broker and watch the saga catch up:
```powershell
. ./scripts/infra-common.ps1; & "$RabbitSbin\rabbitmqctl.bat" start_app
```
5. In `Program.cs` comment out `outbox.UseBusOutbox();`, run `dotnet test`, and explain the failure
   (it takes a couple of minutes to fail). Put it back.

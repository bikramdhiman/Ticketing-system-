# Days 13 and 14: live seat updates and the waiting room

## Day 13: live seat updates (SignalR)

**Problem.** The seat map only knew what it was told when the page loaded. If someone else took A4 while you looked,
you found out by clicking and being refused.

**What was built.**
- Booking has a SignalR hub at `/hubs/seats` (through the gateway). A browser joins the group of the one event it is
  looking at (`Watch`), and leaves it (`Unwatch`). One connection may watch at most 5 events.
- Booking tells that group when seats become **held** (a hold is created), **released** (cancelled, expired, payment
  failed) or **sold** (tickets issued). Sending is wrapped so that a failed push can never fail a booking.
- A browser cannot put a header on a WebSocket, so the token goes in the address as `access_token`, accepted **only**
  for paths under `/hubs`. Elsewhere a token in an address would end up in logs.
- Angular: a `LiveSeats` service wraps the connection. The `events` store keeps a `live` status and applies
  `seatsChanged` to the list of taken seats. If a seat you had picked is taken by someone else it leaves your
  selection with a message. After a reconnect the app **reloads the whole seat map**, because messages sent during the
  gap were missed. The page shows "Live", "Reconnecting" or "Not live".

**The idea to explain in an interview.** The push is a hint for the screen, not a decision. SQL and the unique index
still decide who owns a seat when someone books. A lost, late or duplicate message can make a screen briefly wrong and
can never sell a seat twice. That is why the design is allowed to be "best effort" here.

**Not done.** One hub instance only. With several Booking instances you would add a backplane (Redis) so a message
sent from one instance reaches browsers connected to another.

## Day 14: the waiting room

**Problem.** When a popular event goes on sale, thousands arrive at once. Without protection the system is crushed
and whoever has the fastest script wins.

**How it works.**
1. Events listed in `WaitingRoom:ProtectedEvents` (in the gateway and Booking settings) have a queue.
2. The customer joins (`POST /queue/{eventId}` on the gateway). The line is a Redis **sorted set**; the score is a
   ticket number from a counter, so the order is exact even for two people in the same millisecond. Adding is
   "only if absent", so reloading or joining again keeps the place and never gives a second one.
3. A background timer opens the door every `AdmitInterval` and lets in `AdmitPerInterval` people. It takes them off
   the line and records their admission in **one Lua script**, so nobody is lost between the two steps.
4. An admitted customer receives a **pass**: a signed token naming that customer and that event, valid until their
   admission runs out. It is signed with a different key from sign-in tokens, so a sign-in token cannot be used as a
   pass.
5. **Booking checks the pass** on `POST /bookings` for protected events (403 `waiting_room.required` without one).
   Booking is the one place every purchase goes through, so the assistant cannot be used to skip the queue either:
   its confirm endpoint passes the customer's own pass along.
6. Angular: a 403 with that code sends the customer to `/queue/:id` with their seats still chosen. The page polls
   every 2 seconds, shows the place and a time estimate, and when admitted goes back to the seats, where Hold
   now carries the pass.

**Fairness details.** Place is tied to the signed-in name. A pass cannot be handed to someone else, used on another
event, or kept: it expires. Asking again for a pass never extends it. Without Redis the waiting room answers 503
and the rest of the gateway keeps working.

**Honest limits.** It does not stop one person with many accounts (development sign-in lets anyone be anyone), and
there is no bot detection. Queue and passes are in Redis and in memory of the browser tab only.

## Try it
```powershell
# Make an event protected in both places (gateway and Booking), for example with environment variables:
$env:WaitingRoom__ProtectedEvents__0 = "<event id>"
$env:WaitingRoom__AdmitPerInterval = "1"
$env:WaitingRoom__AdmitInterval = "00:00:10"
```
Start Gateway and Booking, open two browsers as two customers, and book the event: the second person waits.

## Break it on purpose
Booking skips the pass check; the pass ignores the customer or the event; the door lets one extra person in; rejoining
moves someone to the back; the assistant drops the pass; sold seats are never announced; news goes to every
connection; no limit on watched events; a failing push breaks the booking. Each makes a backend test fail. On the
Angular side: hold without the pass, a released seat staying grey, a lost seat staying selected, no redirect to the
queue, a refused pass being kept, polling after admission, the assistant leaving out the pass, passes surviving
sign-out, the live connection not closing, no reload after a reconnect. Each makes a frontend test fail.

## Tests
27 new backend tests (`LiveSeatTests`, `WaitingRoomTests`, `AdmissionEnforcementTests`) and 26 new frontend tests
(`live.spec.ts`, `queue.spec.ts`).

**A note on test speed.** With the new tests the integration project began to fail one run in about eight: the
100-concurrent-buyers tests have a three-second budget and were starved by other test classes starting whole services
beside them. Production code was not the cause (ten runs without the new classes were clean). Test classes now run
one after another (`tests/IntegrationTests/AssemblyInfo.cs`), which takes the suite from about 30 seconds to about
1.5 minutes and made ten runs in a row clean.

## Interview questions
- *Why is the live push not trusted to decide anything?* It can be lost; SQL's unique index is the authority.
- *What happens when the connection drops?* Automatic reconnect, rejoin the event's group, reload the seat map.
- *How do you stop queue jumping?* One entry per customer (add only if absent), order by an atomic counter, a pass
  bound to customer and event, checked where the booking happens.
- *Why a Lua script to admit people?* Remove from the line and record the admission atomically.
- *What breaks with two gateways or two Booking instances?* The queue is in Redis so it is shared; the rate-limit
  counts and SignalR groups are per process (backplane needed for SignalR).

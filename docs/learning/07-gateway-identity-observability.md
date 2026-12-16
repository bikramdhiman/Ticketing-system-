# Day 7: the gateway, identity, email and seeing inside

## Run it
Start the infrastructure, then six terminals:
```powershell
dotnet run --project src/Services/EventCatalog
```
```powershell
dotnet run --project src/Services/Booking
```
```powershell
dotnet run --project src/Services/Payment
```
```powershell
dotnet run --project src/Services/FakePsp
```
```powershell
dotnet run --project src/Services/Notification
```
```powershell
dotnet run --project src/Gateway
```
Sign in, then book the first VIP seat through the gateway:
```powershell
$gw = 'http://localhost:5000'; $token = (Invoke-RestMethod "$gw/auth/token" -Method Post -ContentType 'application/json' -Body '{"customerId":"asha"}').token; $auth = @{ Authorization = "Bearer $token" }
```
```powershell
$show = '22222222-0000-0000-0000-000000000001'; $seat = (Invoke-RestMethod "$gw/events/$show/seats").sections[0].seats[0].seatId; $booking = Invoke-RestMethod "$gw/bookings" -Method Post -Headers $auth -ContentType 'application/json' -Body (@{eventId=$show; seatIds=@($seat)} | ConvertTo-Json); $booking
```
```powershell
Invoke-RestMethod "$gw/bookings/$($booking.id)" -Headers $auth
```
Then look at the email in http://localhost:5080 and the trace in http://localhost:16686 (service `gateway`).

## What each piece does

**API gateway** ([Program.cs](../../src/Gateway/Program.cs), YARP). One address for clients. Which path goes to which
service is configuration ([appsettings.json](../../src/Gateway/appsettings.json)).

**JWT** ([Identity.cs](../../src/BuildingBlocks/ServiceDefaults/Identity.cs)). A token says who you are and carries a
signature. The server checks the signature, so the client cannot edit the name. Booking and Payment check the token
**themselves**, not only the gateway: calling a service directly must not skip the check.

A token is signed, not encrypted. Anyone holding it can read it, and can use it until it expires.

**Rate limiting** ([RateLimits.cs](../../src/Gateway/RateLimits.cs)). Per caller, over a sliding window: 100 requests
per 10 seconds, but only 5 new bookings. Beyond that the answer is 429 with `Retry-After`.

**Notification** ([BookingConfirmedConsumer.cs](../../src/Services/Notification/BookingConfirmedConsumer.cs)).
Booking does not know it exists: it only publishes `BookingConfirmed`. An email cannot be rolled back, so the service
remembers in Redis what it has sent.

**Traces.** One booking is one trace across every service, including the steps that went through RabbitMQ, because a
trace id travels with each request and message ([Observability.cs](../../src/BuildingBlocks/ServiceDefaults/Observability.cs)).

**Metrics.** Each service has `/metrics` in Prometheus format, with our own counters: `ticketing_bookings_total`,
`ticketing_payments_total`, `ticketing_refunds_total`, `ticketing_emails_total`.

**Structured logs.** One JSON object per line. `ReservationId` is a field you can filter on, and `TraceId` links the
line to its trace. For plain text while reading, set the environment variable `Logging__Json` to `false`.

| Signal | Answers |
|---|---|
| Metrics | Is something wrong, and how often? |
| Traces | Where did this one request spend its time or fail? |
| Logs | What exactly happened there? |

## Not good enough for production
- The token endpoint gives anyone a token for any name, and one shared secret signs and checks. A real identity
  provider signs with a private key.
- Rate limits are counted inside one gateway process, and someone with many names gets many allowances.
- The services can still be reached directly, which skips the rate limit. A network rule would stop that.
- `/health` and `/metrics` are open.
- A crash in the middle of sending an email can send it twice: the "sending" note runs out after two minutes and a retry sends it again.
- No Prometheus server or dashboard or alert is set up; only the endpoints exist.

## Interview questions
- *Why a gateway?* Clients get one address, and limits and routing live in one place.
- *If the gateway checks the token, why check again in the service?* Defence in depth: the gateway can be bypassed.
- *How do you follow one request across services and a queue?* A W3C trace context header, which MassTransit carries
  through the outbox with the message.
- *Why not put the customer id in a metric tag?* Each distinct value makes a new time series; it would grow without
  limit. That belongs in logs and traces.

## Try this (about 1 hour)
1. Book a seat and find its trace. Which step took longest?
2. Set FakePsp's latency to 3000 ms (`PUT http://localhost:5006/behaviour`) and compare the traces.
3. Send six bookings quickly and read the `Retry-After` header.
4. Paste your token into a JWT decoder of your own (it is only base64) and see what it reveals.

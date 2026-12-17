# TicketingSystem

[![CI](https://github.com/bikramdhiman/Ticketing-system-/actions/workflows/ci.yml/badge.svg)](https://github.com/bikramdhiman/Ticketing-system-/actions/workflows/ci.yml)

An event-driven ticket-booking platform, rebuilt step by step to learn distributed-systems patterns.
The goal it is built around: **never sell the same seat twice**, even with retries, timeouts and crowds.

## Run

Needs the .NET 10 SDK and SQL Server LocalDB. No Docker.

Start the infrastructure (needs the downloads listed under Infrastructure):

```powershell
./scripts/start-infra.ps1
```

Stop it when you are done:

```powershell
./scripts/stop-infra.ps1
```

The tests need the infrastructure running:

```powershell
dotnet test
```

To book and pay for a seat, run these six, each in its own terminal:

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

Clients talk to the gateway on port 5000. The [Day 7 note](docs/learning/07-gateway-identity-observability.md) shows how
to sign in and book.

## Services

| Service | Port | Job |
|---|---|---|
| Gateway | 5000 | Routing, sign-in (development only), rate limiting, waiting room |
| EventCatalog | 5002 | Events, venues, seat maps |
| Booking | 5003 | Seat holds, reservation saga, tickets |
| Payment | 5004 | Charges, refunds, ledger |
| Notification | 5005 | Email |
| FakePsp | 5006 | Simulated payment provider |
| Assistant | 5007 | Booking assistant (Claude or Gemini): proposes seats, never books |
| Frontend | 4200 | Angular app, development server only; forwards `/api` to the gateway |

## Infrastructure

Everything runs directly on Windows and listens on localhost only. SQL Server LocalDB is a separate install; the
rest lives in the git-ignored `.infra/` folder:

| Needed | Used | Where in `.infra/` | Address |
|---|---|---|---|
| SQL database | SQL Server LocalDB | (not in `.infra/`) | `(localdb)\MSSQLLocalDB` |
| Redis | Garnet 2.2.14 | `dotnet-tools/` | `localhost:6379` |
| Message broker | RabbitMQ 4.4.1 on Erlang 27.3.4.20 | `rabbitmq/`, `erlang/` | `localhost:5672`, UI http://localhost:15672 (guest/guest) |
| Tracing | Jaeger 2.23.0 | `jaeger/` | UI http://localhost:16686, OTLP `localhost:4317` |
| Mail inbox | smtp4dev 3.15.0 | `dotnet-tools/` | SMTP `localhost:2525`, UI http://localhost:5080 |

On a fresh clone, download those versions from the Erlang, RabbitMQ and Jaeger GitHub releases (Windows zips,
unpacked into the folders above) and install the two tools with
`dotnet tool install <garnet-server|rnwood.smtp4dev> --tool-path .infra/dotnet-tools`.

`deploy/docker-compose.yml` is an optional alternative for machines that have a Docker licence. It has not been tested.

## Learning notes

- [Day 1: structure and building blocks](docs/learning/01-foundations.md)
- [Day 2: EventCatalog and CQRS](docs/learning/02-cqrs.md)
- [Day 3: holding seats](docs/learning/03-seat-holds.md)
- [Day 4: messages, outbox and the saga](docs/learning/04-messaging-outbox-saga.md)
- [Day 5: payments, idempotency and the ledger](docs/learning/05-payments-idempotency-ledger.md)
- [Day 6: tickets, refunds, timeouts and webhooks](docs/learning/06-finishing-the-purchase.md)
- [Day 7: gateway, identity, email and observability](docs/learning/07-gateway-identity-observability.md)
- [Day 8: testing and CI](docs/learning/08-testing-and-ci.md)
- [Day 9: failure and recovery](docs/learning/09-failure-and-recovery.md)
- [Day 10: the booking assistant](docs/learning/10-booking-assistant.md)
- [Days 11 and 12: the Angular app and the chat with seat map](docs/learning/11-12-frontend.md)
- [Days 13 and 14: live seat updates and the waiting room](docs/learning/13-14-live-seats-waiting-room.md)

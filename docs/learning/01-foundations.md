# Day 1: structure and building blocks

## What exists now
Six empty services (each only answers `/health`), a SharedKernel library and four unit tests.

## Concepts

**Database per service.** Each service owns its data; nobody else reads its tables. You can change a
schema without breaking another team, but you lose cross-service transactions. That loss is why we need
a saga (Day 4) and an outbox. Here it is one LocalDB instance with a separate database per service:
the boundary is ownership, not hardware.

**Aggregate root** ([AggregateRoot.cs](../../src/BuildingBlocks/SharedKernel/AggregateRoot.cs)). The
consistency boundary. `Reservation` will be one: nothing changes its seats except through its methods,
so its rules cannot be bypassed.

**Entity vs value object.** A reservation is an entity (same id, same thing, even if its status changes).
[Money](../../src/BuildingBlocks/SharedKernel/Money.cs) is a value object (500 INR is 500 INR).

**Domain event.** "ReservationCreated": a fact, past tense. The aggregate records it; publishing it
safely is the outbox's job.

**Result type.** "Seat taken" is a normal outcome during an on-sale, so it is a return value, not an exception.

## Why a SharedKernel is small
Every service depends on it, so each addition couples all of them. Base types belong there;
business rules never do.

## Try this (about 1 hour)
1. Start LocalDB, then run `dotnet run --project src/Services/Booking` and open http://localhost:5003/health.
2. Run `dotnet test`, then break `Entity.Equals` and see which test fails.
3. Add a `Money` subtraction operator with a test. What should happen if the result is negative?
4. Answer in your own words: Booking needs a seat's price, which EventCatalog owns. What are two ways
   to get it without reading EventCatalog's database, and what does each cost? We decide this on Day 3.

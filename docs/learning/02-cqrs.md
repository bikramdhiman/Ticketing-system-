# Day 2: EventCatalog and CQRS

## Run it
```powershell
dotnet run --project src/Services/EventCatalog
```
Then open http://localhost:5002/events. The database `TicketingCatalog` is created and seeded on first start.

## Follow one request (read the files in this order)
`GET /events/{id}`
1. [EventEndpoints.cs](../../src/Services/EventCatalog/Features/EventEndpoints.cs): turns the URL into a `GetEventQuery`.
2. MediatR finds the one handler for that query type.
3. [GetEvent.cs](../../src/Services/EventCatalog/Features/GetEvent.cs): queries the database, returns a `Result`.
4. Back in the endpoint: success is 200, failure is 404.

## Concepts

**CQRS** (Command Query Responsibility Segregation): code that reads is separate from code that changes
data. This service only has queries so far; Booking gets commands on Day 3.
It does *not* require two databases. We use one here.

**MediatR**: the endpoint sends a message and does not know which class handles it. You gain thin
endpoints and one place for cross-cutting steps (pipeline behaviours: logging, validation). You pay with
indirection: "go to definition" does not take you to the handler. For three queries it is more than
needed; we use it to learn the pattern.

**Reads skip the domain model.** Handlers project straight into DTOs (`EventSummary`). SQL fetches only
those columns and EF tracks nothing. The rich classes in `Domain/` matter when data *changes*.

**Vertical slices.** `Features/` has one file per use case, holding query, response and handler together.

**EF Core migrations**: the schema as versioned code, in `Data/Migrations`. To add one after changing a model:
```powershell
dotnet ef migrations add <Name> --project src/Services/EventCatalog -o Data/Migrations
```

**Owned types**: seats belong to a venue and prices to an event, so they have their own tables but are
only reachable through their owner. This is the aggregate boundary expressed in the database.

## Decisions to be able to explain
- **Catalog has no "is this seat taken?"** Availability changes every second and must be exactly right,
  so Booking owns it. The catalog's data changes rarely, so it can be cached heavily.
- **Page size is capped at 50**, whatever the caller asks for.
- **Rules live in code and in the database** (unique seat index): the code gives a clear error, the
  database still holds when two writers race.
- **Migrate on startup only in Development.**

## Known limits
- `search` uses `LIKE '%text%'`, which cannot use an index. Fine for 3 events, not for 3 million; then
  you would use full-text search or a search engine.
- No caching yet.
- Integration tests use LocalDB, so they run on Windows only. CI (Day 9) sets `TEST_SQL_CONNECTION`.

## Try this (about 1 hour)
1. Run the service and call all three endpoints.
2. Stop it, set `"Microsoft.EntityFrameworkCore.Database.Command": "Information"` under `LogLevel` in
   `appsettings.Development.json`, run again and read the SQL behind `GET /events`.
3. Add a `city` filter to `ListEventsQuery`, with a test in `CatalogApiTests`.
4. Answer: Booking needs a seat's price. Should it call the catalog's API during checkout, or keep its
   own copy of prices updated by events? What happens in each case if the catalog is down, or a price
   changes mid-checkout?

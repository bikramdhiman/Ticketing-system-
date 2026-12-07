using MediatR;
using Microsoft.EntityFrameworkCore;
using Ticketing.EventCatalog.Data;

namespace Ticketing.EventCatalog.Features;

public sealed record ListEventsQuery(string? Search, int Page, int PageSize) : IRequest<IReadOnlyList<EventSummary>>;

public sealed record EventSummary(
    Guid Id, string Name, string Venue, string City, DateTimeOffset StartsAt, long FromPriceMinorUnits, string Currency);

public sealed class ListEventsHandler(CatalogDbContext db)
    : IRequestHandler<ListEventsQuery, IReadOnlyList<EventSummary>>
{
    public const int MaxPageSize = 50;

    public async Task<IReadOnlyList<EventSummary>> Handle(ListEventsQuery query, CancellationToken ct)
    {
        // Clamp what the caller sends: nobody gets to ask for a million rows.
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var page = Math.Clamp(query.Page, 1, 10_000);

        var events = db.Events.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Search))
            events = events.Where(e => e.Name.Contains(query.Search));

        // Projection: SQL returns only these columns, and no entities are built or tracked.
        return await (
            from e in events
            join v in db.Venues on e.VenueId equals v.Id
            orderby e.StartsAt, e.Id
            select new EventSummary(
                e.Id, e.Name, v.Name, v.City, e.StartsAt,
                e.SectionPrices.Min(p => p.Price.MinorUnits),
                e.SectionPrices.Select(p => p.Price.Currency).First()))
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);
    }
}

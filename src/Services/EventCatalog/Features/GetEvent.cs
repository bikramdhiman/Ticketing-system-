using MediatR;
using Microsoft.EntityFrameworkCore;
using Ticketing.EventCatalog.Data;
using Ticketing.SharedKernel;

namespace Ticketing.EventCatalog.Features;

public sealed record GetEventQuery(Guid EventId) : IRequest<Result<EventDetails>>;

public sealed record EventDetails(
    Guid Id, string Name, string Venue, string City, DateTimeOffset StartsAt, IReadOnlyList<SectionPriceView> Prices);

public sealed record SectionPriceView(string Section, long PriceMinorUnits, string Currency);

public static class CatalogErrors
{
    public static readonly Error EventNotFound = new("event.not_found", "No event with that id");
}

public sealed class GetEventHandler(CatalogDbContext db) : IRequestHandler<GetEventQuery, Result<EventDetails>>
{
    public async Task<Result<EventDetails>> Handle(GetEventQuery query, CancellationToken ct)
    {
        var details = await (
            from e in db.Events.AsNoTracking()
            join v in db.Venues on e.VenueId equals v.Id
            where e.Id == query.EventId
            select new EventDetails(
                e.Id, e.Name, v.Name, v.City, e.StartsAt,
                e.SectionPrices
                    .OrderByDescending(p => p.Price.MinorUnits)
                    .Select(p => new SectionPriceView(p.Section, p.Price.MinorUnits, p.Price.Currency))
                    .ToList()))
            .SingleOrDefaultAsync(ct);

        return details is null
            ? Result.Failure<EventDetails>(CatalogErrors.EventNotFound)
            : Result.Success(details);
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using Ticketing.EventCatalog.Data;
using Ticketing.SharedKernel;

namespace Ticketing.EventCatalog.Features;

public sealed record GetSeatMapQuery(Guid EventId) : IRequest<Result<SeatMap>>;

public sealed record SeatMap(Guid EventId, IReadOnlyList<SeatMapSection> Sections);

public sealed record SeatMapSection(
    string Section, long PriceMinorUnits, string Currency, IReadOnlyList<SeatView> Seats);

public sealed record SeatView(Guid SeatId, string Row, int Number);

public sealed class GetSeatMapHandler(CatalogDbContext db) : IRequestHandler<GetSeatMapQuery, Result<SeatMap>>
{
    public async Task<Result<SeatMap>> Handle(GetSeatMapQuery query, CancellationToken ct)
    {
        var evt = await db.Events.AsNoTracking()
            .Where(e => e.Id == query.EventId)
            .Select(e => new
            {
                e.VenueId,
                Prices = e.SectionPrices.Select(p => new { p.Section, p.Price.MinorUnits, p.Price.Currency }).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (evt is null)
            return Result.Failure<SeatMap>(CatalogErrors.EventNotFound);

        var seats = await db.Venues.AsNoTracking()
            .Where(v => v.Id == evt.VenueId)
            .SelectMany(v => v.Seats)
            .OrderBy(s => s.Row).ThenBy(s => s.Number)
            .Select(s => new { s.Section, View = new SeatView(s.Id, s.Row, s.Number) })
            .ToListAsync(ct);

        var seatsBySection = seats.ToLookup(s => s.Section, s => s.View);

        // Only priced sections are on sale.
        var sections = evt.Prices
            .OrderByDescending(p => p.MinorUnits)
            .Select(p => new SeatMapSection(p.Section, p.MinorUnits, p.Currency, [.. seatsBySection[p.Section]]))
            .ToList();

        return Result.Success(new SeatMap(query.EventId, sections));
    }
}

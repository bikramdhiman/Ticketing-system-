using MediatR;
using Microsoft.EntityFrameworkCore;
using Ticketing.Booking.Data;
using Ticketing.Booking.Domain;

namespace Ticketing.Booking.Features;

public sealed record GetUnavailableSeatsQuery(Guid EventId) : IRequest<IReadOnlyList<Guid>>;

/// <summary>
/// Seats that cannot be booked right now: sold, or part of a reservation still waiting for payment. This is a
/// guide for choosing seats. The decision is still made when booking, because it can change a moment later.
/// </summary>
public sealed class GetUnavailableSeatsHandler(BookingDbContext db, TimeProvider time)
    : IRequestHandler<GetUnavailableSeatsQuery, IReadOnlyList<Guid>>
{
    public async Task<IReadOnlyList<Guid>> Handle(GetUnavailableSeatsQuery query, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var sold = db.Tickets.AsNoTracking().Where(t => t.EventId == query.EventId).Select(t => t.SeatId);
        var held = db.Reservations.AsNoTracking()
            .Where(r => r.EventId == query.EventId && r.Status == ReservationStatus.Pending && r.ExpiresAt > now)
            .SelectMany(r => r.Seats).Select(s => s.SeatId);
        return await sold.Union(held).ToListAsync(ct);
    }
}

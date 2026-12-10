using Ticketing.Booking.Domain;

namespace Ticketing.Booking.Features;

public sealed record ReservationView(
    Guid Id, Guid EventId, string Status, DateTimeOffset ExpiresAt,
    long TotalMinorUnits, string Currency, IReadOnlyList<Guid> SeatIds)
{
    public static ReservationView From(Reservation r) => new(
        r.Id, r.EventId, r.Status.ToString(), r.ExpiresAt,
        r.Total.MinorUnits, r.Total.Currency, [.. r.Seats.Select(s => s.SeatId)]);
}

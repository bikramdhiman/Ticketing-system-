namespace Ticketing.Booking.Domain;

/// <summary>
/// A sold seat. SQL allows one per seat of an event, which is what finally makes selling it twice impossible,
/// whatever happens to Redis or to the order of messages.
/// </summary>
public sealed class Ticket
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid ReservationId { get; init; }
    public required Guid EventId { get; init; }
    public required Guid SeatId { get; init; }
    public required string CustomerId { get; init; }
    public required DateTimeOffset IssuedAt { get; init; }
}

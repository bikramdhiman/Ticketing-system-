namespace Ticketing.Contracts;

// Messages that cross service boundaries. Other services depend on these shapes, so change them only by
// adding fields. They are deliberately separate from Booking's internal domain events.

/// <summary>Event: seats are held and a reservation was saved.</summary>
public sealed record BookingStarted(
    Guid ReservationId, Guid CatalogEventId, string CustomerId,
    long AmountMinorUnits, string Currency, DateTimeOffset ExpiresAt);

/// <summary>Event: the buyer gave the reservation up.</summary>
public sealed record BookingCancelled(Guid ReservationId);

/// <summary>Command: asks Payment to take the money.</summary>
public sealed record RequestPayment(Guid ReservationId, string CustomerId, long AmountMinorUnits, string Currency);

/// <summary>Event: the buyer has paid and the tickets are theirs.</summary>
public sealed record BookingConfirmed(Guid ReservationId, string CustomerId);

public static class Queues
{
    public const string RequestPayment = "request-payment";
    public const string RefundPayment = "refund-payment";
}

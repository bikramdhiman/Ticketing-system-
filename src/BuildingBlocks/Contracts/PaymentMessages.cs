namespace Ticketing.Contracts;

/// <summary>Event: the money was taken.</summary>
public sealed record PaymentSucceeded(Guid ReservationId, Guid PaymentId, long AmountMinorUnits, string Currency);

/// <summary>Event: the provider refused. Not used for "we do not know yet".</summary>
public sealed record PaymentFailed(Guid ReservationId, Guid PaymentId, string Reason);

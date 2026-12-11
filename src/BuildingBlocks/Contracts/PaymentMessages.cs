namespace Ticketing.Contracts;

/// <summary>Event: the money was taken.</summary>
public sealed record PaymentSucceeded(Guid ReservationId, Guid PaymentId, long AmountMinorUnits, string Currency);

/// <summary>Event: the provider refused. Not used for "we do not know yet".</summary>
public sealed record PaymentFailed(Guid ReservationId, Guid PaymentId, string Reason);

/// <summary>Command: asks Payment to give the money back.</summary>
public sealed record RefundPayment(Guid ReservationId, string Reason);

/// <summary>Event: the money was given back.</summary>
public sealed record PaymentRefunded(Guid ReservationId, Guid PaymentId, long AmountMinorUnits, string Currency);

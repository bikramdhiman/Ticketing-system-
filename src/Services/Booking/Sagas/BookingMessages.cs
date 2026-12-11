namespace Ticketing.Booking.Sagas;

// Messages that never leave the Booking service.

/// <summary>Command: the money is in, turn the held seats into tickets.</summary>
public sealed record IssueTickets(Guid ReservationId);

public sealed record TicketsIssued(Guid ReservationId);

public sealed record TicketsRejected(Guid ReservationId, string Reason);

/// <summary>Command: the purchase will not happen, mark the reservation and free its seats.</summary>
public sealed record CloseReservation(Guid ReservationId, bool Expired);

/// <summary>Event: no payment arrived in time.</summary>
public sealed record BookingExpired(Guid ReservationId);

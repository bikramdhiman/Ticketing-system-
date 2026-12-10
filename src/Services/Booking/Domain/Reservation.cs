using Ticketing.SharedKernel;

namespace Ticketing.Booking.Domain;

public enum ReservationStatus { Pending, Cancelled }

// CatalogEventId is the concert; the inherited EventId identifies the message itself.
public sealed record ReservationCreated(Guid ReservationId, Guid CatalogEventId) : DomainEvent;
public sealed record ReservationCancelled(Guid ReservationId, Guid CatalogEventId) : DomainEvent;

public static class ReservationErrors
{
    public const int MaxSeats = 6;

    public static readonly Error SeatCount = new("seats.count", $"Choose between 1 and {MaxSeats} seats");
    public static readonly Error DuplicateSeats = new("seats.duplicate", "The same seat is listed twice");
    public static readonly Error UnknownSeat = new("seats.unknown", "A seat is not part of this event");
    public static readonly Error SeatUnavailable = new("seats.unavailable", "Someone else is holding one of these seats");
    public static readonly Error EventNotFound = new("event.not_found", "No event with that id");
    public static readonly Error CatalogUnavailable = new("catalog.unavailable", "Cannot check seats right now, try again");
    public static readonly Error NotFound = new("reservation.not_found", "No such reservation");
    public static readonly Error NotPending = new("reservation.not_pending", "Only a pending reservation can be cancelled");
    public static readonly Error Conflict = new("reservation.conflict", "The reservation changed meanwhile, reload and retry");
}

public sealed class Reservation : AggregateRoot<Guid>
{
    private readonly List<ReservationSeat> _seats = [];

    private Reservation() { } // for EF Core

    public Guid EventId { get; private set; }
    public string CustomerId { get; private set; } = "";
    public ReservationStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public IReadOnlyList<ReservationSeat> Seats => _seats;

    /// <summary>SQL Server bumps this on every update; saving with a stale value fails.</summary>
    public byte[] RowVersion { get; private set; } = [];

    public Money Total => _seats.Select(s => s.Price).Aggregate((a, b) => a + b);

    public static Result<Reservation> Create(
        Guid id, Guid eventId, string customerId,
        IReadOnlyCollection<ReservationSeat> seats, DateTimeOffset now, TimeSpan holdFor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);

        if (seats.Count is < 1 or > ReservationErrors.MaxSeats)
            return Result.Failure<Reservation>(ReservationErrors.SeatCount);
        if (seats.Select(s => s.SeatId).Distinct().Count() != seats.Count)
            return Result.Failure<Reservation>(ReservationErrors.DuplicateSeats);

        var reservation = new Reservation
        {
            Id = id,
            EventId = eventId,
            CustomerId = customerId,
            Status = ReservationStatus.Pending,
            CreatedAt = now,
            ExpiresAt = now + holdFor
        };
        reservation._seats.AddRange(seats);
        reservation.Raise(new ReservationCreated(id, eventId));
        return Result.Success(reservation);
    }

    public Result Cancel()
    {
        if (Status != ReservationStatus.Pending)
            return Result.Failure(ReservationErrors.NotPending);

        Status = ReservationStatus.Cancelled;
        Raise(new ReservationCancelled(Id, EventId));
        return Result.Success();
    }
}

/// <summary>The price is copied at booking time: a later catalog change cannot alter what the buyer agreed to.</summary>
public sealed class ReservationSeat
{
    private ReservationSeat() { }

    public ReservationSeat(Guid seatId, string section, Money price)
    {
        SeatId = seatId;
        Section = section;
        Price = price;
    }

    public Guid SeatId { get; private set; }
    public string Section { get; private set; } = "";
    public Money Price { get; private set; } = null!;
}

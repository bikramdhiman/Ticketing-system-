using Ticketing.SharedKernel;

namespace Ticketing.Booking.Domain;

public enum ReservationStatus
{
    Pending,
    /// <summary>Paid, and the tickets are issued.</summary>
    Confirmed,
    /// <summary>Given up by the buyer.</summary>
    Cancelled,
    PaymentFailed,
    /// <summary>No payment arrived while the seats were held.</summary>
    Expired,
    /// <summary>Paid, but a seat had already been sold to someone else. The money is refunded.</summary>
    Rejected
}

// CatalogEventId is the concert; the inherited EventId identifies the message itself.
public sealed record ReservationCreated(Guid ReservationId, Guid CatalogEventId) : DomainEvent;
public sealed record ReservationCancelled(Guid ReservationId, Guid CatalogEventId) : DomainEvent;

public static class ReservationErrors
{
    public const int MaxSeats = 6;

    public static readonly Error SeatCount = new("seats.count", $"Choose between 1 and {MaxSeats} seats");
    public static readonly Error DuplicateSeats = new("seats.duplicate", "The same seat is listed twice");
    public static readonly Error UnknownSeat = new("seats.unknown", "A seat is not part of this event");
    public static readonly Error SeatUnavailable = new("seats.unavailable", "One of these seats is held or sold");
    public static readonly Error EventNotFound = new("event.not_found", "No event with that id");
    public static readonly Error CatalogUnavailable = new("catalog.unavailable", "Cannot check seats right now, try again");
    public static readonly Error NotFound = new("reservation.not_found", "No such reservation");
    public static readonly Error NotPending = new("reservation.not_pending", "Only a pending reservation can be cancelled");
    public static readonly Error Conflict = new("reservation.conflict", "The reservation changed meanwhile, reload and retry");
    public static readonly Error HoldsUnavailable = new("holds.unavailable", "Seats cannot be held right now, try again");
    public const int MaxKeyLength = 100;

    public static readonly Error KeyTooLong = new("request.key_too_long", $"An Idempotency-Key has at most {MaxKeyLength} characters");
    public static readonly Error KeyReused = new("request.key_reused", "This Idempotency-Key was used for a different booking");
    public static readonly Error InProgress = new("request.in_progress", "This booking is still being made, try again");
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

    /// <summary>The buyer's name for this attempt to book. A retry carries the same one. Null if none was sent.</summary>
    public string? IdempotencyKey { get; private set; }

    /// <summary>SQL Server bumps this on every update; saving with a stale value fails.</summary>
    public byte[] RowVersion { get; private set; } = [];

    public Money Total => _seats.Select(s => s.Price).Aggregate((a, b) => a + b);

    public static Result<Reservation> Create(
        Guid id, Guid eventId, string customerId,
        IReadOnlyCollection<ReservationSeat> seats, DateTimeOffset now, TimeSpan holdFor,
        string? idempotencyKey = null)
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
            ExpiresAt = now + holdFor,
            IdempotencyKey = idempotencyKey
        };
        reservation._seats.AddRange(seats);
        reservation.Raise(new ReservationCreated(id, eventId));
        return Result.Success(reservation);
    }

    public Result Cancel()
    {
        var closed = Close(ReservationStatus.Cancelled);
        if (closed.IsSuccess)
            Raise(new ReservationCancelled(Id, EventId));
        return closed;
    }

    public Result Confirm() => Close(ReservationStatus.Confirmed);
    public Result FailPayment() => Close(ReservationStatus.PaymentFailed);
    public Result Expire() => Close(ReservationStatus.Expired);
    public Result Reject() => Close(ReservationStatus.Rejected);

    /// <summary>Is this the booking that was asked for? The order of the seats does not matter.</summary>
    public bool IsFor(Guid eventId, IReadOnlyCollection<Guid> seatIds) =>
        EventId == eventId && seatIds.Count == _seats.Count && _seats.All(s => seatIds.Contains(s.SeatId));

    /// <summary>A reservation is decided once: every outcome starts from Pending and is final.</summary>
    private Result Close(ReservationStatus outcome)
    {
        if (Status != ReservationStatus.Pending)
            return Result.Failure(ReservationErrors.NotPending);

        Status = outcome;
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

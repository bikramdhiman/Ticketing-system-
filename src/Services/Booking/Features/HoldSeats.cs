using MassTransit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using Ticketing.Booking.Data;
using Ticketing.Booking.Domain;
using Ticketing.Booking.Infrastructure;
using Ticketing.Booking.Realtime;
using Ticketing.ServiceDefaults;
using Ticketing.SharedKernel;

namespace Ticketing.Booking.Features;

public sealed record HoldSeatsCommand(
    Guid EventId, string CustomerId, IReadOnlyList<Guid> SeatIds, string? IdempotencyKey = null)
    : IRequest<Result<ReservationView>>;

public sealed record BookingOptions
{
    public TimeSpan HoldDuration { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan ExpirySweepInterval { get; init; } = TimeSpan.FromSeconds(5);
}

public sealed class HoldSeatsHandler(
    BookingDbContext db, CatalogClient catalog, SeatHolds holds, BookingOptions options, TimeProvider time,
    IPublishEndpoint bus, TicketingMetrics metrics, ISeatNotifier notifier, ILogger<HoldSeatsHandler> log)
    : IRequestHandler<HoldSeatsCommand, Result<ReservationView>>
{
    // Longer than a request can take. Only matters if the process dies while the marker is set.
    private static readonly TimeSpan RequestMarker = TimeSpan.FromSeconds(30);

    public async Task<Result<ReservationView>> Handle(HoldSeatsCommand command, CancellationToken ct)
    {
        if (command.IdempotencyKey is not { } key)
            return await Book(command, ct);
        if (key.Length > ReservationErrors.MaxKeyLength)
            return Result.Failure<ReservationView>(ReservationErrors.KeyTooLong);

        var attempt = Guid.NewGuid();
        try
        {
            if (!await holds.TryStartRequestAsync(command.CustomerId, key, attempt, RequestMarker))
                return Result.Failure<ReservationView>(ReservationErrors.InProgress);
        }
        catch (RedisException exception)
        {
            return HoldsDown(exception);
        }
        try
        {
            // A retry gets the booking it already made, as it is now. Nothing is held or charged again.
            var earlier = await db.Reservations.AsNoTracking().SingleOrDefaultAsync(
                r => r.CustomerId == command.CustomerId && r.IdempotencyKey == key, ct);
            if (earlier is null)
                return await Book(command, ct);
            return earlier.IsFor(command.EventId, command.SeatIds)
                ? Result.Success(ReservationView.From(earlier))
                : Result.Failure<ReservationView>(ReservationErrors.KeyReused);
        }
        finally
        {
            await holds.FinishRequestAsync(command.CustomerId, key, attempt);
        }
    }

    private async Task<Result<ReservationView>> Book(HoldSeatsCommand command, CancellationToken ct)
    {
        // 1. Which seats exist, and what do they cost? Never trust a price sent by the client.
        var seatMap = await catalog.GetSeatMapAsync(command.EventId, ct);
        if (!seatMap.IsSuccess)
            return Result.Failure<ReservationView>(seatMap.Error!);

        var onSale = seatMap.Value.Sections
            .SelectMany(section => section.Seats.Select(seat => (seat.SeatId, Section: section)))
            .ToDictionary(x => x.SeatId, x => x.Section);

        if (!command.SeatIds.All(onSale.ContainsKey))
            return Result.Failure<ReservationView>(ReservationErrors.UnknownSeat);

        var seats = command.SeatIds
            .Select(id => new ReservationSeat(id, onSale[id].Section,
                new Money(onSale[id].PriceMinorUnits, onSale[id].Currency)))
            .ToList();

        var created = Reservation.Create(
            Guid.NewGuid(), command.EventId, command.CustomerId, seats, time.GetUtcNow(), options.HoldDuration,
            command.IdempotencyKey);
        if (!created.IsSuccess)
            return Result.Failure<ReservationView>(created.Error!);
        var reservation = created.Value;

        // 2. Claim the seats before writing anything: losers are turned away without touching SQL.
        //    Without Redis nobody can be admitted safely, so say so at once instead of waiting.
        bool won;
        try
        {
            won = await holds.TryHoldAsync(command.EventId, command.SeatIds, reservation.Id, options.HoldDuration);
        }
        catch (RedisException exception)
        {
            return HoldsDown(exception);
        }
        if (!won)
        {
            metrics.Booking("seat_unavailable");
            return Result.Failure<ReservationView>(ReservationErrors.SeatUnavailable);
        }

        // 3. Redis and SQL cannot share a transaction. If the save fails, undo the claim;
        //    if this process dies right here, the TTL frees the seats.
        try
        {
            // A sold seat has no hold any more, so ask SQL. Only the buyer who won the hold gets this far.
            if (await db.Tickets.AnyAsync(
                    t => t.EventId == command.EventId && command.SeatIds.Contains(t.SeatId), ct))
            {
                await holds.TryReleaseAsync(command.EventId, command.SeatIds, reservation.Id);
                metrics.Booking("seat_unavailable");
                return Result.Failure<ReservationView>(ReservationErrors.SeatUnavailable);
            }

            db.Reservations.Add(reservation);
            await bus.PublishEventsOf(reservation, ct);
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // Must not hide the real failure; a hold that is not released runs out by itself.
            await holds.TryReleaseAsync(command.EventId, command.SeatIds, reservation.Id);
            throw;
        }

        await notifier.ChangedAsync(command.EventId, command.SeatIds, SeatState.Held);
        metrics.Booking("created");
        log.LogInformation("Reservation {ReservationId} created for {SeatCount} seats",
            reservation.Id, command.SeatIds.Count);
        return Result.Success(ReservationView.From(reservation));
    }

    private Result<ReservationView> HoldsDown(RedisException exception)
    {
        log.LogError(exception, "Redis is not available, so no seat can be held");
        metrics.Booking("holds_unavailable");
        return Result.Failure<ReservationView>(ReservationErrors.HoldsUnavailable);
    }
}

using MassTransit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Ticketing.Booking.Data;
using Ticketing.Booking.Domain;
using Ticketing.Booking.Infrastructure;
using Ticketing.SharedKernel;

namespace Ticketing.Booking.Features;

public sealed record HoldSeatsCommand(Guid EventId, string CustomerId, IReadOnlyList<Guid> SeatIds)
    : IRequest<Result<ReservationView>>;

public sealed record BookingOptions
{
    public TimeSpan HoldDuration { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan ExpirySweepInterval { get; init; } = TimeSpan.FromSeconds(5);
}

public sealed class HoldSeatsHandler(
    BookingDbContext db, CatalogClient catalog, SeatHolds holds, BookingOptions options, TimeProvider time,
    IPublishEndpoint bus)
    : IRequestHandler<HoldSeatsCommand, Result<ReservationView>>
{
    public async Task<Result<ReservationView>> Handle(HoldSeatsCommand command, CancellationToken ct)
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
            Guid.NewGuid(), command.EventId, command.CustomerId, seats, time.GetUtcNow(), options.HoldDuration);
        if (!created.IsSuccess)
            return Result.Failure<ReservationView>(created.Error!);
        var reservation = created.Value;

        // 2. Claim the seats before writing anything: losers are turned away without touching SQL.
        if (!await holds.TryHoldAsync(command.EventId, command.SeatIds, reservation.Id, options.HoldDuration))
            return Result.Failure<ReservationView>(ReservationErrors.SeatUnavailable);

        // 3. Redis and SQL cannot share a transaction. If the save fails, undo the claim;
        //    if this process dies right here, the TTL frees the seats.
        try
        {
            // A sold seat has no hold any more, so ask SQL. Only the buyer who won the hold gets this far.
            if (await db.Tickets.AnyAsync(
                    t => t.EventId == command.EventId && command.SeatIds.Contains(t.SeatId), ct))
            {
                await holds.ReleaseAsync(command.EventId, command.SeatIds, reservation.Id);
                return Result.Failure<ReservationView>(ReservationErrors.SeatUnavailable);
            }

            db.Reservations.Add(reservation);
            await bus.PublishEventsOf(reservation, ct);
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            await holds.ReleaseAsync(command.EventId, command.SeatIds, reservation.Id);
            throw;
        }

        return Result.Success(ReservationView.From(reservation));
    }
}

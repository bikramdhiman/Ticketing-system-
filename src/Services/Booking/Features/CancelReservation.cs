using MassTransit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Ticketing.Booking.Data;
using Ticketing.Booking.Domain;
using Ticketing.Booking.Infrastructure;
using Ticketing.Booking.Realtime;
using Ticketing.SharedKernel;

namespace Ticketing.Booking.Features;

public sealed record CancelReservationCommand(Guid ReservationId, string CustomerId) : IRequest<Result>;

public sealed class CancelReservationHandler(
    BookingDbContext db, SeatHolds holds, IPublishEndpoint bus, ISeatNotifier seats, ILogger<CancelReservationHandler> log)
    : IRequestHandler<CancelReservationCommand, Result>
{
    public async Task<Result> Handle(CancelReservationCommand command, CancellationToken ct)
    {
        // Someone else's reservation looks exactly like a missing one.
        var reservation = await db.Reservations.SingleOrDefaultAsync(
            r => r.Id == command.ReservationId && r.CustomerId == command.CustomerId, ct);
        if (reservation is null)
            return Result.Failure(ReservationErrors.NotFound);

        var cancelled = reservation.Cancel();
        if (!cancelled.IsSuccess)
            return cancelled;

        await bus.PublishEventsOf(reservation, ct);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(ReservationErrors.Conflict);
        }

        // Release only after the cancellation is durable. If Redis is down the cancellation still stands
        // and the hold runs out by itself.
        if (!await holds.TryReleaseAsync(reservation.EventId, reservation.Seats.Select(s => s.SeatId), reservation.Id))
            log.LogWarning("Reservation {ReservationId} cancelled, but its hold could not be released", reservation.Id);
        await seats.ChangedAsync(
            reservation.EventId, [.. reservation.Seats.Select(s => s.SeatId)], SeatState.Released);
        return Result.Success();
    }
}

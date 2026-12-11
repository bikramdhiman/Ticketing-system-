using MassTransit;
using Microsoft.EntityFrameworkCore;
using Ticketing.Booking.Data;
using Ticketing.Booking.Domain;
using Ticketing.Booking.Infrastructure;

namespace Ticketing.Booking.Sagas;

public sealed class CloseReservationConsumer(BookingDbContext db, SeatHolds holds) : IConsumer<CloseReservation>
{
    public async Task Consume(ConsumeContext<CloseReservation> context)
    {
        var reservation = await db.Reservations.SingleOrDefaultAsync(
            r => r.Id == context.Message.ReservationId, context.CancellationToken);
        if (reservation is null || reservation.Status == ReservationStatus.Confirmed)
            return;

        // Does nothing if the buyer cancelled first.
        _ = context.Message.Expired ? reservation.Expire() : reservation.FailPayment();
        await db.SaveChangesAsync(context.CancellationToken);

        await holds.ReleaseAsync(reservation.EventId, reservation.Seats.Select(s => s.SeatId), reservation.Id);
    }
}

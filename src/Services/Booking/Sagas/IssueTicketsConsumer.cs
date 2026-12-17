using MassTransit;
using Microsoft.EntityFrameworkCore;
using Ticketing.Booking.Data;
using Ticketing.Booking.Domain;
using Ticketing.Booking.Infrastructure;
using Ticketing.Booking.Realtime;

namespace Ticketing.Booking.Sagas;

/// <summary>
/// The decisive step. Tickets and the Confirmed status are saved in one transaction. If two reservations race
/// for a seat, the unique index fails one save; its retry then sees the seat as sold.
/// </summary>
public sealed class IssueTicketsConsumer(
    BookingDbContext db, SeatHolds holds, TimeProvider time, ISeatNotifier seats, ILogger<IssueTicketsConsumer> log)
    : IConsumer<IssueTickets>
{
    public async Task Consume(ConsumeContext<IssueTickets> context)
    {
        var id = context.Message.ReservationId;
        var ct = context.CancellationToken;
        var reservation = await db.Reservations.SingleOrDefaultAsync(r => r.Id == id, ct);

        if (reservation is null || reservation.Status is not (ReservationStatus.Pending or ReservationStatus.Confirmed))
        {
            // For example, the buyer cancelled while the payment was on its way.
            await context.Publish(new TicketsRejected(id, "reservation is no longer open"));
            return;
        }

        if (reservation.Status == ReservationStatus.Pending)
        {
            var seatIds = reservation.Seats.Select(s => s.SeatId).ToList();
            if (await db.Tickets.AnyAsync(t => t.EventId == reservation.EventId && seatIds.Contains(t.SeatId), ct))
            {
                reservation.Reject();
                log.LogWarning("Reservation {ReservationId} rejected: a seat was already sold", id);
                await context.Publish(new TicketsRejected(id, "a seat was already sold"));
            }
            else
            {
                db.Tickets.AddRange(seatIds.Select(seatId => new Ticket
                {
                    ReservationId = id,
                    EventId = reservation.EventId,
                    SeatId = seatId,
                    CustomerId = reservation.CustomerId,
                    IssuedAt = time.GetUtcNow()
                }));
                reservation.Confirm();
                log.LogInformation("Issuing {SeatCount} tickets for {ReservationId}", seatIds.Count, id);
                await context.Publish(new TicketsIssued(id));
            }

            // Sold seats are now guarded by the Tickets table, so the temporary holds can go.
            await db.SaveChangesAsync(ct);
            // Only clean-up: the Tickets table now guards these seats, so Redis being down must not hold tickets back.
            await holds.TryReleaseAsync(reservation.EventId, seatIds, id);
            if (reservation.Status == ReservationStatus.Confirmed)
                await seats.ChangedAsync(reservation.EventId, seatIds, SeatState.Sold);
            return;
        }

        await context.Publish(new TicketsIssued(id));
    }
}

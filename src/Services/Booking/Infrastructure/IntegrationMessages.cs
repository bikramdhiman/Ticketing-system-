using MassTransit;
using Ticketing.Booking.Domain;
using Ticketing.Contracts;

namespace Ticketing.Booking.Infrastructure;

public static class IntegrationMessages
{
    /// <summary>
    /// Turns the aggregate's domain events into messages for other services. Call it BEFORE SaveChanges:
    /// the outbox only adds rows to the DbContext, so the change and its message are committed together.
    /// </summary>
    public static async Task PublishEventsOf(
        this IPublishEndpoint bus, Reservation reservation, CancellationToken ct)
    {
        foreach (var domainEvent in reservation.DomainEvents)
        {
            object message = domainEvent switch
            {
                ReservationCreated => new BookingStarted(
                    reservation.Id, reservation.EventId, reservation.CustomerId,
                    reservation.Total.MinorUnits, reservation.Total.Currency, reservation.ExpiresAt),
                ReservationCancelled => new BookingCancelled(reservation.Id),
                _ => throw new InvalidOperationException($"No message for {domainEvent.GetType().Name}")
            };
            await bus.Publish(message, message.GetType(), ct);
        }

        reservation.ClearDomainEvents();
    }
}

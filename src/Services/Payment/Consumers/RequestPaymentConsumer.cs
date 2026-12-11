using MassTransit;
using Microsoft.EntityFrameworkCore;
using Ticketing.Contracts;
using Ticketing.Payment.Data;
using Ticketing.Payment.Domain;

namespace Ticketing.Payment.Consumers;

/// <summary>Payment's own command: the order is on record, now take the money.</summary>
public sealed record ChargePayment(Guid PaymentId);

/// <summary>
/// Step one: write down what is owed before touching the provider, so that every attempt to take money
/// has a record, even if the process dies halfway.
/// </summary>
public sealed class RequestPaymentConsumer(PaymentDbContext db, TimeProvider clock) : IConsumer<RequestPayment>
{
    public async Task Consume(ConsumeContext<RequestPayment> context)
    {
        var request = context.Message;
        if (await db.Payments.AnyAsync(p => p.ReservationId == request.ReservationId, context.CancellationToken))
            return;

        var payment = new PaymentOrder(request.ReservationId, request.CustomerId,
            request.AmountMinorUnits, request.Currency, clock.GetUtcNow());
        db.Payments.Add(payment);

        // Goes to the outbox, so it is sent only if the order is really saved.
        await context.Send(new Uri("queue:charge-payment"), new ChargePayment(payment.Id));
    }
}

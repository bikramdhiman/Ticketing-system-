using MassTransit;
using Microsoft.EntityFrameworkCore;
using Ticketing.Contracts;
using Ticketing.Payment.Data;
using Ticketing.Payment.Domain;
using Ticketing.Payment.Infrastructure;

namespace Ticketing.Payment.Consumers;

/// <summary>Step two: ask the provider, then save the result, the ledger lines and the event together.</summary>
public sealed class ChargePaymentConsumer(PaymentDbContext db, PspClient psp, TimeProvider clock)
    : IConsumer<ChargePayment>
{
    public async Task Consume(ConsumeContext<ChargePayment> context)
    {
        var payment = await db.Payments.SingleAsync(p => p.Id == context.Message.PaymentId, context.CancellationToken);
        if (payment.Status != PaymentStatus.Pending)
            return;

        // The key comes from the reservation, so every retry is recognised by the provider as the same charge.
        var charge = await psp.ChargeAsync($"reservation-{payment.ReservationId}", payment.ReservationId.ToString(),
            payment.AmountMinorUnits, payment.Currency, context.CancellationToken);

        if (charge.Succeeded)
        {
            db.LedgerEntries.AddRange(payment.Succeed(charge.ChargeId, clock.GetUtcNow()));
            await context.Publish(new PaymentSucceeded(
                payment.ReservationId, payment.Id, payment.AmountMinorUnits, payment.Currency));
        }
        else
        {
            var reason = charge.DeclineReason ?? "declined";
            payment.Fail(charge.ChargeId, reason);
            await context.Publish(new PaymentFailed(payment.ReservationId, payment.Id, reason));
        }
    }
}

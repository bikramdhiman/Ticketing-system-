using MassTransit;
using Microsoft.EntityFrameworkCore;
using Ticketing.Contracts;
using Ticketing.Payment.Data;
using Ticketing.Payment.Domain;
using Ticketing.Payment.Infrastructure;
using Ticketing.ServiceDefaults;

namespace Ticketing.Payment.Consumers;

/// <summary>Compensation: undoes a charge that should not stand.</summary>
public sealed class RefundPaymentConsumer(
    PaymentDbContext db, PspClient psp, TimeProvider clock, TicketingMetrics metrics,
    ILogger<RefundPaymentConsumer> log)
    : IConsumer<RefundPayment>
{
    public async Task Consume(ConsumeContext<RefundPayment> context)
    {
        var payment = await db.Payments.SingleAsync(
            p => p.ReservationId == context.Message.ReservationId, context.CancellationToken);
        if (payment.Status == PaymentStatus.Refunded)
            return;

        await psp.RefundAsync($"refund-{payment.ReservationId}", payment.ProviderChargeId!, context.CancellationToken);

        db.LedgerEntries.AddRange(payment.Refund(clock.GetUtcNow()));
        await context.Publish(new PaymentRefunded(
            payment.ReservationId, payment.Id, payment.AmountMinorUnits, payment.Currency));
        metrics.Refund();
        log.LogInformation("Refunded {ReservationId}: {Reason}", payment.ReservationId, context.Message.Reason);
    }
}

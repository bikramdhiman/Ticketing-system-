using MassTransit;
using Ticketing.Contracts;
using Ticketing.Payment.Data;
using Ticketing.Payment.Domain;

namespace Ticketing.Payment.Infrastructure;

public static class Settlement
{
    /// <summary>
    /// Records the provider's answer. It can arrive as the reply to our request or as a webhook, so both use this.
    /// The caller saves: status, ledger lines and event are committed together.
    /// </summary>
    public static async Task SettleAsync(
        this PaymentDbContext db, PaymentOrder payment, bool succeeded, string chargeId, string? declineReason,
        IPublishEndpoint bus, DateTimeOffset now)
    {
        if (succeeded)
        {
            db.LedgerEntries.AddRange(payment.Succeed(chargeId, now));
            await bus.Publish(new PaymentSucceeded(
                payment.ReservationId, payment.Id, payment.AmountMinorUnits, payment.Currency));
        }
        else
        {
            var reason = declineReason ?? "declined";
            payment.Fail(chargeId, reason);
            await bus.Publish(new PaymentFailed(payment.ReservationId, payment.Id, reason));
        }
    }
}

using MassTransit;
using Microsoft.EntityFrameworkCore;
using Ticketing.Payment.Consumers;
using Ticketing.Payment.Data;
using Ticketing.Payment.Domain;
using Ticketing.ServiceDefaults;

namespace Ticketing.Payment.Infrastructure;

/// <summary>
/// Looks for payments whose outcome nobody has recorded, and asks the provider what really happened.
/// Replies, retries and webhooks can all fail; this is the net underneath them.
///
///   provider has a charge  -> record its outcome
///   provider has none      -> the request never got through: send it again (same key, so it is safe)
///   provider cannot answer -> do nothing, ask again next time
/// </summary>
public sealed class PaymentReconciler(
    IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider time, TicketingMetrics metrics,
    ILogger<PaymentReconciler> log) : BackgroundService
{
    private TimeSpan CheckEvery => configuration.GetValue("Payment:ReconcileEvery", TimeSpan.FromSeconds(30));

    // Longer than the provider timeout and the retries, or this would race with the normal path.
    private TimeSpan WaitAtLeast => configuration.GetValue("Payment:ReconcileAfter", TimeSpan.FromMinutes(2));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(CheckEvery);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await CheckAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(exception, "Reconciling payments failed; trying again at the next tick");
            }
        }
    }

    private async Task CheckAsync(CancellationToken ct)
    {
        var cutoff = time.GetUtcNow() - WaitAtLeast;
        List<Guid> stuck;
        await using (var scope = scopes.CreateAsyncScope())
        {
            stuck = await scope.ServiceProvider.GetRequiredService<PaymentDbContext>().Payments.AsNoTracking()
                .Where(p => p.Status == PaymentStatus.Pending && p.CreatedAt < cutoff)
                .OrderBy(p => p.CreatedAt).Select(p => p.Id).Take(50).ToListAsync(ct);
        }

        foreach (var id in stuck)
        {
            try
            {
                await ReconcileAsync(id, ct);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                // The provider may be down, or the normal path may have just settled it. Either way: next time.
                log.LogWarning(exception, "Could not reconcile payment {PaymentId} yet", id);
            }
        }
    }

    private async Task ReconcileAsync(Guid paymentId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        var payment = await db.Payments.SingleAsync(p => p.Id == paymentId, ct);
        if (payment.Status != PaymentStatus.Pending)
            return;

        var charge = await scope.ServiceProvider.GetRequiredService<PspClient>()
            .FindChargeAsync(payment.ReservationId.ToString(), ct);
        if (charge is null)
        {
            log.LogWarning("Provider has no charge for {ReservationId}; asking it to charge again", payment.ReservationId);
            var queue = await scope.ServiceProvider.GetRequiredService<ISendEndpointProvider>()
                .GetSendEndpoint(new Uri("queue:charge-payment"));
            await queue.Send(new ChargePayment(payment.Id), ct);
        }
        else
        {
            await db.SettleAsync(payment, charge.Succeeded, charge.ChargeId, charge.DeclineReason,
                scope.ServiceProvider.GetRequiredService<IPublishEndpoint>(), time.GetUtcNow());
            metrics.Payment("reconciled");
            log.LogWarning("Payment for {ReservationId} was settled by reconciliation: {Status}",
                payment.ReservationId, payment.Status);
        }

        // Saves the new status and releases the messages. If the normal path settled it first, RowVersion
        // refuses this save and the exception is caught by the caller.
        await db.SaveChangesAsync(ct);
    }
}

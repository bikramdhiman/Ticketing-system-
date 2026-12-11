using MassTransit;
using Microsoft.EntityFrameworkCore;
using Ticketing.Booking.Data;
using Ticketing.Booking.Features;

namespace Ticketing.Booking.Sagas;

/// <summary>
/// The saga only wakes up when a message arrives, so something has to notice silence. This looks for purchases
/// still waiting after their hold ended and tells the saga. Telling it twice is harmless.
/// </summary>
public sealed class ExpirySweeper(
    IServiceScopeFactory scopes, BookingOptions options, TimeProvider time, ILogger<ExpirySweeper> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.ExpirySweepInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await SweepAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(exception, "Looking for expired bookings failed; trying again at the next tick");
            }
        }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        var now = time.GetUtcNow();
        var overdue = await db.BookingStates.AsNoTracking()
            .Where(s => s.CurrentState == nameof(BookingSaga.AwaitingPayment) && s.ExpiresAt < now)
            .OrderBy(s => s.ExpiresAt)
            .Select(s => s.CorrelationId)
            .Take(100)
            .ToListAsync(ct);
        if (overdue.Count == 0)
            return;

        var bus = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();
        foreach (var id in overdue)
            await bus.Publish(new BookingExpired(id), ct);
        await db.SaveChangesAsync(ct); // releases the outbox messages
    }
}

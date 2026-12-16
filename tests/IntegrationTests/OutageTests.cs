using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ticketing.Booking.Data;
using Ticketing.Booking.Domain;
using Ticketing.Booking.Features;
using Ticketing.Contracts;
using Ticketing.FakePsp;
using Ticketing.Payment.Domain;
using MassTransit;

namespace Ticketing.IntegrationTests;

/// <summary>The payment service with a reconciler that checks after one second instead of two minutes.</summary>
public sealed class ReconcilingPaymentApi : PaymentApi
{
    public ReconcilingPaymentApi() => ReconcileAfter = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Payments that the normal path (reply, retries, webhook) could not settle, and the job that finds them.
/// </summary>
public sealed class ReconciliationTests(ReconcilingPaymentApi api) : IClassFixture<ReconcilingPaymentApi>
{
    private static readonly PspBehaviour Works = new() { DropWebhookRate = 1 };

    private async Task Send(Guid reservationId)
    {
        var endpoint = await api.Services.GetRequiredService<IBus>()
            .GetSendEndpoint(new Uri($"queue:{Queues.RequestPayment}"));
        await endpoint.Send(new RequestPayment(reservationId, "asha", 1_600_000, "INR"));
    }

    private Task ParkedInErrorQueue(Guid reservationId) => TestBroker.Eventually(async () =>
        (await TestBroker.PeekAsync(api.VirtualHost, "charge-payment_error")).Contains(
            (await api.PaymentFor(reservationId))?.Id.ToString() ?? "not saved yet"), "the message in the error queue");

    [Fact]
    public async Task A_charge_that_never_reached_the_provider_is_sent_again_once_it_is_back()
    {
        api.Psp.Behaviour = Works with { ErrorRate = 1 };
        var id = Guid.NewGuid();
        await Send(id);
        await ParkedInErrorQueue(id); // every retry failed: only the reconciler can finish this now
        Assert.Equal(PaymentStatus.Pending, (await api.PaymentFor(id))!.Status);

        api.Psp.Behaviour = Works;

        await api.Settled(id, PaymentStatus.Succeeded);
        Assert.Equal(1, api.Psp.Charges.Count(c => c.Reference == id.ToString()));
        Assert.Equal(2, (await api.LedgerFor(id)).Count);
    }

    [Fact]
    public async Task A_charge_the_provider_made_but_we_could_not_record_is_found_and_recorded()
    {
        api.Psp.Behaviour = Works with { LatencyMs = 1500 };
        var id = Guid.NewGuid();
        await Send(id);
        // The provider has the charge, and its answer is still on its way (slow on purpose).
        await TestBroker.Eventually(
            () => Task.FromResult(api.Psp.Charges.Any(c => c.Reference == id.ToString())), "the provider to charge");

        api.Outage.Down = true; // now our database cannot save the answer
        try
        {
            await ParkedInErrorQueue(id);
            Assert.Equal(PaymentStatus.Pending, (await api.PaymentFor(id))!.Status);
            Assert.Equal(1, api.Psp.Charges.Count(c => c.Reference == id.ToString())); // money taken, nothing recorded
        }
        finally
        {
            api.Outage.Down = false;
        }

        await api.Settled(id, PaymentStatus.Succeeded);
        Assert.Equal(1, api.Psp.Charges.Count(c => c.Reference == id.ToString()));
        Assert.Equal(2, (await api.LedgerFor(id)).Count);
        await TestBroker.Eventually(() => Task.FromResult(api.Succeeded.Any(e => e.ReservationId == id)),
            "PaymentSucceeded");
    }
}

/// <summary>Booking and Payment while the broker or Redis disappears for a while.</summary>
public sealed class OutageTests
{
    private static readonly PspBehaviour Slow = new() { LatencyMs = 3000, DropWebhookRate = 1 };

    [Fact]
    public async Task A_purchase_survives_the_broker_vanishing_in_the_middle()
    {
        using var broker = FaultProxy.ForBroker();
        var system = PurchaseSystem.Through(broker, null);
        try
        {
            await system.InitializeAsync();
            system.Payment.Psp.Behaviour = Slow;
            var seats = await system.FreshSeats(1);
            var reservation = await system.Book("asha", seats);
            await TestBroker.Eventually(async () => await system.Payment.PaymentFor(reservation.Id) is not null,
                "the payment to start");

            broker.Cut(); // the bank is still working on the charge, and now nobody can talk to RabbitMQ
            await Task.Delay(4000);
            broker.Restore();

            await system.Ends(reservation.Id, "Confirmed", ReservationStatus.Confirmed);
            Assert.Single(await system.TicketsFor(seats));
            Assert.Equal(1, system.Payment.Psp.Charges.Count(c => c.Reference == reservation.Id.ToString()));
            Assert.Equal(2, (await system.Payment.LedgerFor(reservation.Id)).Count);
        }
        finally
        {
            await system.DisposeAsync();
        }
    }

    [Fact]
    public async Task While_Redis_is_down_booking_says_so_at_once_and_cancelling_still_works()
    {
        using var redis = FaultProxy.ForRedis();
        var system = PurchaseSystem.Through(null, redis);
        try
        {
            await system.InitializeAsync();
            system.Payment.Psp.Behaviour = Slow; // keep the first booking open
            var first = await system.Book("asha", await system.FreshSeats(1));
            var buyer = system.As("asha");

            redis.Cut();

            var clock = Stopwatch.StartNew();
            var refused = await system.Hold("ravi", await system.FreshSeats(1));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), $"took {clock.Elapsed.TotalSeconds:0.0}s to refuse");

            // Reading does not need Redis, and a cancellation is saved in SQL even if the hold cannot be released.
            Assert.Equal(HttpStatusCode.OK, (await buyer.GetAsync($"/bookings/{first.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await buyer.DeleteAsync($"/bookings/{first.Id}")).StatusCode);

            redis.Restore();

            var seats = await system.FreshSeats(1);
            await TestBroker.Eventually(
                async () => (await system.Hold("ravi", seats)).StatusCode == HttpStatusCode.Created,
                "booking to work again");
        }
        finally
        {
            await system.DisposeAsync();
        }
    }
}

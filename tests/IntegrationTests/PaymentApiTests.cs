using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ticketing.Contracts;
using Ticketing.EventCatalog.Data;
using Ticketing.EventCatalog.Features;
using Ticketing.FakePsp;
using Ticketing.Payment.Data;
using Ticketing.Payment.Domain;
using Ticketing.Payment.Features;
using Ticketing.Payment.Infrastructure;
using Ticketing.Booking.Features;

namespace Ticketing.IntegrationTests;

/// <summary>The fake provider, run in memory.</summary>
public sealed class ProviderApi : WebApplicationFactory<PspStore>;

/// <summary>The real Payment service calling the fake provider, with a throwaway database and virtual host.</summary>
public class PaymentApi : WebApplicationFactory<PaymentDbContext>, IAsyncLifetime
{
    private readonly string _database = $"PaymentTests_{Guid.NewGuid():N}";

    /// <summary>Set to share a virtual host with another service, which then creates and deletes it.</summary>
    public string? SharedVirtualHost { get; init; }

    public string VirtualHost => SharedVirtualHost ?? _database;

    public ProviderApi Provider { get; } = new();

    public PspStore Psp => Provider.Services.GetRequiredService<PspStore>();

    public ConcurrentBag<PaymentSucceeded> Succeeded { get; } = [];

    public ConcurrentBag<PaymentFailed> Failed { get; } = [];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var sql = Environment.GetEnvironmentVariable("TEST_SQL_CONNECTION")
            ?? @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true";

        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Payment", $"{sql};Database={_database}");
        builder.UseSetting("ConnectionStrings:RabbitMq", TestBroker.ConnectionString(VirtualHost));
        for (var i = 0; i < 3; i++)
            builder.UseSetting($"Payment:RetryDelaysMs:{i}", "200");
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient<PspClient>()
                .ConfigurePrimaryHttpMessageHandler(() => Provider.Server.CreateHandler());
            services.Configure<MassTransitHostOptions>(options => options.WaitUntilStarted = true);
        });
    }

    public async Task InitializeAsync()
    {
        if (SharedVirtualHost is null)
            await TestBroker.CreateAsync(VirtualHost);

        // Listens for what Payment announces, as the booking saga will.
        var listener = Services.GetRequiredService<IReceiveEndpointConnector>()
            .ConnectReceiveEndpoint($"listener-{_database}", (_, endpoint) =>
            {
                endpoint.Handler<PaymentSucceeded>(context => { Succeeded.Add(context.Message); return Task.CompletedTask; });
                endpoint.Handler<PaymentFailed>(context => { Failed.Add(context.Message); return Task.CompletedTask; });
            });
        await listener.Ready;
    }

    public async Task<PaymentOrder?> PaymentFor(Guid reservationId)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentDbContext>()
            .Payments.AsNoTracking().SingleOrDefaultAsync(p => p.ReservationId == reservationId);
    }

    public async Task<List<LedgerEntry>> LedgerFor(Guid reservationId)
    {
        var payment = await PaymentFor(reservationId);
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentDbContext>()
            .LedgerEntries.AsNoTracking().Where(e => e.PaymentId == payment!.Id).ToListAsync();
    }

    public Task Settled(Guid reservationId, PaymentStatus status) => TestBroker.Eventually(
        async () => (await PaymentFor(reservationId))?.Status == status, $"the payment to be {status}");

    async Task IAsyncLifetime.DisposeAsync()
    {
        await using (var scope = Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PaymentDbContext>().Database.EnsureDeletedAsync();

        await DisposeAsync();
        await Provider.DisposeAsync();
        if (SharedVirtualHost is null)
            await TestBroker.DeleteAsync(VirtualHost);
    }
}

public sealed class PaymentApiTests : IClassFixture<PaymentApi>
{
    private const long Amount = 1_600_000;
    private readonly PaymentApi api;

    public PaymentApiTests(PaymentApi api)
    {
        this.api = api;
        api.Psp.Behaviour = new PspBehaviour(); // each test starts with a provider that works
    }

    private static RequestPayment Request(Guid reservationId) => new(reservationId, "asha", Amount, "INR");

    private async Task Send(RequestPayment request, Guid? messageId = null)
    {
        var endpoint = await api.Services.GetRequiredService<IBus>()
            .GetSendEndpoint(new Uri($"queue:{Queues.RequestPayment}"));
        await endpoint.Send(request, context => context.MessageId = messageId ?? NewId.NextGuid());
    }

    private int ChargesFor(Guid reservationId) => api.Psp.Charges.Count(c => c.Reference == reservationId.ToString());

    [Fact]
    public async Task A_payment_request_charges_once_writes_a_balanced_ledger_and_announces_it()
    {
        var id = Guid.NewGuid();

        await Send(Request(id));

        await api.Settled(id, PaymentStatus.Succeeded);
        var ledger = await api.LedgerFor(id);
        Assert.Equal(Amount, ledger.Single(e => e.Account == Accounts.ProviderReceivable).DebitMinorUnits);
        Assert.Equal(Amount, ledger.Single(e => e.Account == Accounts.TicketSales).CreditMinorUnits);
        Assert.Equal(ledger.Sum(e => e.DebitMinorUnits), ledger.Sum(e => e.CreditMinorUnits));
        Assert.Equal(1, ChargesFor(id));
        await TestBroker.Eventually(() => Task.FromResult(api.Succeeded.Any(e => e.ReservationId == id)),
            "PaymentSucceeded");

        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Customer-Id", "asha");
        var view = await client.GetFromJsonAsync<PaymentView>($"/payments/{id}");
        Assert.Equal("Succeeded", view!.Status);
        Assert.Equal(2, view.Ledger.Count);
    }

    [Fact]
    public async Task The_same_request_arriving_again_does_not_charge_again()
    {
        var id = Guid.NewGuid();
        var messageId = Guid.NewGuid();

        await Send(Request(id), messageId);
        await api.Settled(id, PaymentStatus.Succeeded);
        await Send(Request(id), messageId); // redelivery: stopped by the inbox
        await Send(Request(id));            // a second message for the same reservation: stopped by the payment record
        await Task.Delay(2000);             // nothing should happen, so there is nothing to wait for

        Assert.Equal(1, ChargesFor(id));
        Assert.Equal(2, (await api.LedgerFor(id)).Count);
        Assert.Single(api.Succeeded, e => e.ReservationId == id);
    }

    [Fact]
    public async Task A_lost_answer_is_retried_without_charging_twice()
    {
        api.Psp.Behaviour = new PspBehaviour { LostResponseRate = 1 };
        var id = Guid.NewGuid();

        await Send(Request(id));

        await api.Settled(id, PaymentStatus.Succeeded);
        Assert.Equal(1, ChargesFor(id));
        Assert.Equal(2, (await api.LedgerFor(id)).Count);
    }

    [Fact]
    public async Task A_declined_card_fails_the_payment_and_books_nothing()
    {
        api.Psp.Behaviour = new PspBehaviour { DeclineRate = 1 };
        var id = Guid.NewGuid();

        await Send(Request(id));

        await api.Settled(id, PaymentStatus.Failed);
        Assert.Equal("insufficient_funds", (await api.PaymentFor(id))!.FailureReason);
        Assert.Empty(await api.LedgerFor(id));
        await TestBroker.Eventually(() => Task.FromResult(api.Failed.Any(e => e.ReservationId == id)), "PaymentFailed");
    }

    [Fact]
    public async Task A_provider_outage_leaves_the_payment_pending_and_parks_the_message()
    {
        api.Psp.Behaviour = new PspBehaviour { ErrorRate = 1 };
        var id = Guid.NewGuid();

        await Send(Request(id));

        // Retries run out and the message lands in the error queue, ready to be moved back later.
        await TestBroker.Eventually(
            async () => (await TestBroker.PeekAsync(api.VirtualHost, "charge-payment_error")).Contains(
                (await api.PaymentFor(id))?.Id.ToString() ?? "not saved yet"),
            "the message in the error queue");
        Assert.Equal(PaymentStatus.Pending, (await api.PaymentFor(id))!.Status); // unknown is not the same as failed
        Assert.Empty(await api.LedgerFor(id));
        Assert.DoesNotContain(api.Failed, e => e.ReservationId == id);
    }

    [Fact]
    public async Task The_provider_charges_once_per_idempotency_key()
    {
        var provider = api.Provider.CreateClient();
        async Task<HttpResponseMessage> Charge(string key, long amount)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/charges")
            {
                Content = JsonContent.Create(new ChargeRequest(key, amount, "INR"))
            };
            request.Headers.Add("Idempotency-Key", key);
            return await provider.SendAsync(request);
        }
        var key = Guid.NewGuid().ToString();

        var together = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Charge(key, 500)));
        var changed = await Charge(key, 900);

        var charges = await Task.WhenAll(together.Select(r => r.Content.ReadFromJsonAsync<Charge>()));
        Assert.Single(charges.Select(c => c!.ChargeId).Distinct());
        Assert.Equal(1, api.Psp.Charges.Count(c => c.Reference == key));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, changed.StatusCode);
    }
}

/// <summary>Booking and Payment together on one virtual host, from the seat to the money.</summary>
public sealed class BookingToPaymentTests
{
    [Fact]
    public async Task Booking_seats_ends_with_the_catalog_price_being_charged()
    {
        var booking = new BookingApi();
        await booking.InitializeAsync();
        var payment = new PaymentApi { SharedVirtualHost = booking.VirtualHost };
        try
        {
            await payment.InitializeAsync();
            var buyer = booking.CreateClient();
            buyer.DefaultRequestHeaders.Add("X-Customer-Id", "asha");
            var map = await booking.Catalog.CreateClient()
                .GetFromJsonAsync<SeatMap>($"/events/{CatalogSeeder.RockNightId}/seats");
            var seats = map!.Sections[0].Seats.Take(2).Select(s => s.SeatId).ToList();

            var response = await buyer.PostAsJsonAsync("/bookings",
                new HoldSeatsRequest(CatalogSeeder.RockNightId, seats));
            var reservation = (await response.Content.ReadFromJsonAsync<ReservationView>())!;

            await payment.Settled(reservation.Id, PaymentStatus.Succeeded);
            Assert.Equal(reservation.TotalMinorUnits, (await payment.PaymentFor(reservation.Id))!.AmountMinorUnits);
        }
        finally
        {
            await ((IAsyncLifetime)payment).DisposeAsync();
            await ((IAsyncLifetime)booking).DisposeAsync();
        }
    }
}

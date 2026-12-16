using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Ticketing.Contracts;
using Ticketing.FakePsp;
using Ticketing.Payment.Data;
using Ticketing.Payment.Domain;
using Ticketing.Payment.Features;
using Ticketing.Payment.Infrastructure;

namespace Ticketing.IntegrationTests;

/// <summary>The fake provider, run in memory. Its webhooks go to the handler given here.</summary>
public sealed class ProviderApi(Func<HttpMessageHandler> merchant) : WebApplicationFactory<PspStore>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development"); // webhook address and secret
        builder.ConfigureTestServices(services => services
            .AddHttpClient(Webhooks.ClientName)
            .ConfigurePrimaryHttpMessageHandler(merchant));
    }
}

/// <summary>While Down is true, every save to the database fails.</summary>
public sealed class SaveOutage : SaveChangesInterceptor
{
    public volatile bool Down;

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default) =>
        Down ? throw new DbUpdateException("simulated database outage") : base.SavingChangesAsync(eventData, result, ct);
}

/// <summary>The real Payment service calling the fake provider, with a throwaway database and virtual host.</summary>
public class PaymentApi : WebApplicationFactory<PaymentDbContext>, IAsyncLifetime
{
    private readonly string _database = $"PaymentTests_{Guid.NewGuid():N}";

    /// <summary>Set to share a virtual host with another service, which then creates and deletes it.</summary>
    public string? SharedVirtualHost { get; init; }

    public string VirtualHost => SharedVirtualHost ?? _database;

    /// <summary>Reach the broker some other way, for example through a FaultProxy.</summary>
    public string? BrokerAddress { get; init; }

    /// <summary>How long a payment may stay pending before the reconciler checks on it. Long: off.</summary>
    public TimeSpan ReconcileAfter { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Make every save fail, as if SQL Server were down.</summary>
    public SaveOutage Outage { get; } = new();

    private ProviderApi? _provider;

    public ProviderApi Provider => _provider ??= new ProviderApi(() => Server.CreateHandler());

    public PspStore Psp => Provider.Services.GetRequiredService<PspStore>();

    public ConcurrentBag<PaymentSucceeded> Succeeded { get; } = [];

    public ConcurrentBag<PaymentFailed> Failed { get; } = [];

    public ConcurrentBag<PaymentRefunded> Refunded { get; } = [];

    private string Sql => (Environment.GetEnvironmentVariable("TEST_SQL_CONNECTION")
        ?? @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true")
        + $";Database={_database}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Payment", Sql);
        builder.UseSetting("ConnectionStrings:RabbitMq", TestBroker.ConnectionString(VirtualHost, BrokerAddress));
        builder.UseSetting("Payment:ReconcileAfter", ReconcileAfter.ToString());
        builder.UseSetting("Payment:ReconcileEvery", "00:00:00.500");
        for (var i = 0; i < 3; i++)
            builder.UseSetting($"Payment:RetryDelaysMs:{i}", "200");
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient<PspClient>()
                .ConfigurePrimaryHttpMessageHandler(() => Provider.Server.CreateHandler());
            services.Configure<MassTransitHostOptions>(options => options.WaitUntilStarted = true);
            services.ConfigureDbContext<PaymentDbContext>(options => options.AddInterceptors(Outage));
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
                endpoint.Handler<PaymentRefunded>(context => { Refunded.Add(context.Message); return Task.CompletedTask; });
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
        // Stop the service first: its background work must not be using the database while it is dropped.
        await DisposeAsync();
        var options = new DbContextOptionsBuilder<PaymentDbContext>().UseSqlServer(Sql).Options;
        await using (var db = new PaymentDbContext(options))
            await db.Database.EnsureDeletedAsync();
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
        api.Psp.Behaviour = Works; // each test starts with a provider that works
    }

    // No webhooks unless a test asks for them, so it is clear which path settled a payment.
    private static readonly PspBehaviour Works = new() { DropWebhookRate = 1 };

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

        var client = api.CreateClient().SignIn(api.Services, "asha");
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
        api.Psp.Behaviour = Works with { LostResponseRate = 1 };
        var id = Guid.NewGuid();

        await Send(Request(id));

        await api.Settled(id, PaymentStatus.Succeeded);
        Assert.Equal(1, ChargesFor(id));
        Assert.Equal(2, (await api.LedgerFor(id)).Count);
    }

    [Fact]
    public async Task A_declined_card_fails_the_payment_and_books_nothing()
    {
        api.Psp.Behaviour = Works with { DeclineRate = 1 };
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
        api.Psp.Behaviour = Works with { ErrorRate = 1 };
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
    public async Task A_message_that_can_never_work_is_parked_and_does_not_block_the_rest()
    {
        var poison = Guid.NewGuid(); // a payment that does not exist
        var queue = await api.Services.GetRequiredService<IBus>().GetSendEndpoint(new Uri("queue:charge-payment"));
        await queue.Send(new Ticketing.Payment.Consumers.ChargePayment(poison));
        var id = Guid.NewGuid();

        await Send(Request(id));

        await api.Settled(id, PaymentStatus.Succeeded);
        await TestBroker.Eventually(
            async () => (await TestBroker.PeekAsync(api.VirtualHost, "charge-payment_error")).Contains(poison.ToString()),
            "the bad message in the error queue");
    }

    private async Task<HttpStatusCode> Notify(object notice, string secret = "dev-only-webhook-secret")
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(notice, JsonSerializerOptions.Web);
        using var content = new ByteArrayContent(body);
        content.Headers.ContentType = new("application/json");
        content.Headers.Add("X-Psp-Signature",
            Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body)));
        return (await api.CreateClient().PostAsync("/webhooks/psp", content)).StatusCode;
    }

    [Fact]
    public async Task A_signed_webhook_settles_a_pending_payment_once()
    {
        api.Psp.Behaviour = Works with { ErrorRate = 1 }; // our own request never gets an answer
        var id = Guid.NewGuid();
        await Send(Request(id));
        await TestBroker.Eventually(async () => await api.PaymentFor(id) is not null, "the pending payment");
        var notice = new PspEvent($"evt_{id:N}", "charge.succeeded", "ch_from_webhook", id.ToString(), null);

        Assert.Equal(HttpStatusCode.Unauthorized, await Notify(notice, secret: "a guess"));
        Assert.Equal(PaymentStatus.Pending, (await api.PaymentFor(id))!.Status);

        Assert.Equal(HttpStatusCode.OK, await Notify(notice));
        Assert.Equal(HttpStatusCode.OK, await Notify(notice));

        Assert.Equal(PaymentStatus.Succeeded, (await api.PaymentFor(id))!.Status);
        Assert.Equal(2, (await api.LedgerFor(id)).Count);
        await TestBroker.Eventually(() => Task.FromResult(api.Succeeded.Any(e => e.ReservationId == id)),
            "PaymentSucceeded");
        await Task.Delay(1500);
        Assert.Single(api.Succeeded, e => e.ReservationId == id);
    }

    [Fact]
    public async Task A_webhook_that_beats_a_slow_reply_still_books_the_money_once()
    {
        // The provider sends the webhook (twice) while we are still waiting for its reply.
        api.Psp.Behaviour = new PspBehaviour { LatencyMs = 4000, WebhookDelayMs = 100, DuplicateWebhookRate = 1 };
        var id = Guid.NewGuid();

        var waiting = Stopwatch.StartNew();
        await Send(Request(id));

        await api.Settled(id, PaymentStatus.Succeeded);
        // Settled by the webhook, without queueing behind the consumer that is still waiting.
        Assert.True(waiting.Elapsed < TimeSpan.FromSeconds(3), $"The webhook was held up: {waiting.Elapsed}");
        await Task.Delay(5000); // let the slow reply arrive and be dealt with
        Assert.Equal(2, (await api.LedgerFor(id)).Count);
        Assert.Equal(1, ChargesFor(id));
        Assert.Single(api.Succeeded, e => e.ReservationId == id);
        Assert.DoesNotContain((await api.PaymentFor(id))!.Id.ToString(),
            await TestBroker.PeekAsync(api.VirtualHost, "charge-payment_error"));
    }

    [Fact]
    public async Task A_refund_asked_for_twice_is_made_once_and_the_ledger_nets_to_zero()
    {
        var id = Guid.NewGuid();
        await Send(Request(id));
        await api.Settled(id, PaymentStatus.Succeeded);
        var chargeId = (await api.PaymentFor(id))!.ProviderChargeId;
        var refunds = await api.Services.GetRequiredService<IBus>()
            .GetSendEndpoint(new Uri($"queue:{Queues.RefundPayment}"));

        await refunds.Send(new RefundPayment(id, "test"));
        await api.Settled(id, PaymentStatus.Refunded);
        await refunds.Send(new RefundPayment(id, "test"));
        await Task.Delay(2000);

        Assert.Single(api.Psp.Refunds, r => r.ChargeId == chargeId);
        var ledger = await api.LedgerFor(id);
        Assert.Equal(4, ledger.Count);
        foreach (var account in ledger.GroupBy(e => e.Account))
            Assert.Equal(0, account.Sum(e => e.DebitMinorUnits - e.CreditMinorUnits));
        Assert.Single(api.Refunded, e => e.ReservationId == id);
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

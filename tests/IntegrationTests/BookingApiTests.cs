using System.Net;
using System.Net.Http.Json;
using System.Text;
using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ticketing.Booking.Data;
using Ticketing.Booking.Features;
using Ticketing.Booking.Infrastructure;
using Ticketing.Booking.Sagas;
using Ticketing.Contracts;
using Ticketing.EventCatalog.Data;
using Ticketing.EventCatalog.Features;

namespace Ticketing.IntegrationTests;

/// <summary>
/// The real Booking service talking to the real EventCatalog (both in memory), a throwaway database
/// and the local Redis and RabbitMQ. Needs scripts/start-infra.ps1. Each instance works in its own RabbitMQ
/// virtual host, so a running copy of the app and the tests never see each other's messages.
/// </summary>
public sealed class BookingApi : WebApplicationFactory<BookingDbContext>, IAsyncLifetime
{
    private readonly string _database = $"BookingTests_{Guid.NewGuid():N}";

    public CatalogApi Catalog { get; } = new();

    /// <summary>Set to point at a broker address of your own, for example one where nothing listens.</summary>
    public string? RabbitMqAddress { get; init; }

    private static readonly string RabbitMq =
        Environment.GetEnvironmentVariable("TEST_RABBITMQ_CONNECTION") ?? "amqp://127.0.0.1:5672/";

    // RabbitMQ's management API, used to create the virtual host and to look inside a queue.
    private static readonly HttpClient Broker = new()
    {
        BaseAddress = new Uri(Environment.GetEnvironmentVariable("TEST_RABBITMQ_API") ?? "http://127.0.0.1:15672/api/"),
        DefaultRequestHeaders = { Authorization = new("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes("guest:guest"))) }
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var sql = Environment.GetEnvironmentVariable("TEST_SQL_CONNECTION")
            ?? @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true";

        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Booking", $"{sql};Database={_database}");
        builder.UseSetting("ConnectionStrings:Redis",
            Environment.GetEnvironmentVariable("TEST_REDIS_CONNECTION") ?? "127.0.0.1:6379");
        // A key space of its own, so holds from the running app or an earlier run cannot interfere.
        builder.UseSetting("Booking:HoldKeyPrefix", _database);
        builder.UseSetting("ConnectionStrings:RabbitMq", RabbitMqAddress ?? $"{RabbitMq}{_database}");
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient<CatalogClient>()
                .ConfigurePrimaryHttpMessageHandler(() => Catalog.Server.CreateHandler());
            // Queues must exist before a test publishes, or RabbitMQ drops the message.
            if (RabbitMqAddress is null)
                services.Configure<MassTransitHostOptions>(options => options.WaitUntilStarted = true);
        });
    }

    public async Task InitializeAsync()
    {
        if (RabbitMqAddress is not null)
            return;
        (await Broker.PutAsync($"vhosts/{_database}", null)).EnsureSuccessStatusCode();
        (await Broker.PutAsJsonAsync($"permissions/{_database}/guest",
            new { configure = ".*", write = ".*", read = ".*" })).EnsureSuccessStatusCode();
    }

    /// <summary>The messages sitting in a queue; they stay there.</summary>
    public async Task<string> PeekQueueAsync(string queue)
    {
        var response = await Broker.PostAsJsonAsync($"queues/{_database}/{queue}/get",
            new { count = 100, ackmode = "ack_requeue_true", encoding = "auto" });
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : "";
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await using (var scope = Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<BookingDbContext>().Database.EnsureDeletedAsync();

        await DisposeAsync();
        await ((IAsyncLifetime)Catalog).DisposeAsync();
        if (RabbitMqAddress is null)
            await Broker.DeleteAsync($"vhosts/{_database}");
    }
}

public sealed class BookingApiTests(BookingApi api) : IClassFixture<BookingApi>
{
    private static readonly Guid Show = CatalogSeeder.RockNightId;
    private static int _nextSeat;

    /// <summary>Each test takes seats nobody else in this run uses.</summary>
    private async Task<List<Guid>> FreshSeats(int count)
    {
        var map = await api.Catalog.CreateClient().GetFromJsonAsync<SeatMap>($"/events/{Show}/seats");
        var start = Interlocked.Add(ref _nextSeat, count) - count;
        return [.. map!.Sections.SelectMany(s => s.Seats).Select(s => s.SeatId).Skip(start).Take(count)];
    }

    private HttpClient As(string customer)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Customer-Id", customer);
        return client;
    }

    private static Task<HttpResponseMessage> Hold(HttpClient client, IEnumerable<Guid> seats, Guid? show = null) =>
        client.PostAsJsonAsync("/bookings", new HoldSeatsRequest(show ?? Show, [.. seats]));

    [Fact]
    public async Task Holding_seats_creates_a_pending_reservation_priced_by_the_catalog()
    {
        var buyer = As("asha");
        var seats = await FreshSeats(2);

        var response = await Hold(buyer, seats);
        var created = await response.Content.ReadFromJsonAsync<ReservationView>();
        var loaded = await buyer.GetFromJsonAsync<ReservationView>(response.Headers.Location);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("Pending", loaded!.Status);
        Assert.Equal(1_600_000, loaded.TotalMinorUnits); // two VIP seats at 8000 INR
        Assert.Equal(created!.Id, loaded.Id);
    }

    [Fact]
    public async Task A_hundred_buyers_for_one_seat_give_exactly_one_reservation()
    {
        var seat = await FreshSeats(1);
        var buyers = Enumerable.Range(1, 100).Select(i => As($"buyer-{i}")).ToList();

        var responses = await Task.WhenAll(buyers.Select(buyer => Hold(buyer, seat)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(99, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        Assert.Equal(1, await db.Reservations.CountAsync(r => r.Seats.Any(s => s.SeatId == seat[0])));
    }

    [Fact]
    public async Task A_request_that_loses_one_seat_gets_none_of_them()
    {
        var seats = await FreshSeats(2);
        Assert.Equal(HttpStatusCode.Created, (await Hold(As("first"), [seats[0]])).StatusCode);

        var both = await Hold(As("second"), [seats[1], seats[0]]);
        var other = await Hold(As("third"), [seats[1]]);

        Assert.Equal(HttpStatusCode.Conflict, both.StatusCode);
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
    }

    [Fact]
    public async Task Cancelling_frees_the_seat_and_cannot_be_repeated()
    {
        var buyer = As("asha");
        var seat = await FreshSeats(1);
        var location = (await Hold(buyer, seat)).Headers.Location;

        Assert.Equal(HttpStatusCode.NoContent, (await buyer.DeleteAsync(location)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await buyer.DeleteAsync(location)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Hold(As("next"), seat)).StatusCode);
    }

    [Fact]
    public async Task Other_customers_cannot_see_or_cancel_a_reservation()
    {
        var location = (await Hold(As("owner"), await FreshSeats(1))).Headers.Location;
        var stranger = As("stranger");

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(location)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.DeleteAsync(location)).StatusCode);
    }

    [Fact]
    public async Task Bad_requests_are_rejected()
    {
        var buyer = As("asha");
        var seat = (await FreshSeats(1))[0];
        var seven = await FreshSeats(7);

        Assert.Equal(HttpStatusCode.BadRequest, (await Hold(buyer, [])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Hold(buyer, seven)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Hold(buyer, [seat, seat])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Hold(buyer, [Guid.NewGuid()])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Hold(buyer, [seat], Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Hold(api.CreateClient(), [seat])).StatusCode); // no customer
    }

    [Fact]
    public async Task A_catalog_outage_is_reported_as_503()
    {
        var offline = api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services
            .AddHttpClient<CatalogClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new Unreachable())));
        var client = offline.CreateClient();
        client.DefaultRequestHeaders.Add("X-Customer-Id", "asha");

        var response = await Hold(client, [Guid.NewGuid()]);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task A_hold_expires_and_only_its_owner_can_release_it()
    {
        var holds = api.Services.GetRequiredService<SeatHolds>();
        Guid show = Guid.NewGuid(), seat = Guid.NewGuid(), first = Guid.NewGuid(), second = Guid.NewGuid();

        Assert.True(await holds.TryHoldAsync(show, [seat], first, TimeSpan.FromMilliseconds(200)));
        await Task.Delay(500);
        Assert.True(await holds.TryHoldAsync(show, [seat], second, TimeSpan.FromMinutes(1)));

        // The slow first buyer comes back late and must not free the second buyer's hold.
        Assert.Equal(0, await holds.ReleaseAsync(show, [seat], first));
        Assert.Equal(1, await holds.ReleaseAsync(show, [seat], second));
    }

    [Fact]
    public async Task Saving_a_stale_reservation_is_refused()
    {
        var response = await Hold(As("asha"), await FreshSeats(1));
        var id = (await response.Content.ReadFromJsonAsync<ReservationView>())!.Id;

        await using var scopeA = api.Services.CreateAsyncScope();
        await using var scopeB = api.Services.CreateAsyncScope();
        var dbA = scopeA.ServiceProvider.GetRequiredService<BookingDbContext>();
        var dbB = scopeB.ServiceProvider.GetRequiredService<BookingDbContext>();
        var copyA = await dbA.Reservations.SingleAsync(r => r.Id == id);
        var copyB = await dbB.Reservations.SingleAsync(r => r.Id == id);

        copyA.Cancel();
        await dbA.SaveChangesAsync();
        copyB.Cancel(); // still believes it is Pending

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => dbB.SaveChangesAsync());
    }

    private async Task<Guid> Book()
    {
        var response = await Hold(As("asha"), await FreshSeats(1));
        return (await response.Content.ReadFromJsonAsync<ReservationView>())!.Id;
    }

    /// <summary>Messages are handled in the background, so wait for the saga instead of expecting it at once.</summary>
    private async Task<BookingState> SagaIn(string state, Guid reservationId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            await using var scope = api.Services.CreateAsyncScope();
            var saga = await scope.ServiceProvider.GetRequiredService<BookingDbContext>()
                .BookingStates.AsNoTracking().SingleOrDefaultAsync(s => s.CorrelationId == reservationId);
            if (saga?.CurrentState == state)
                return saga;
            Assert.True(DateTime.UtcNow < deadline, $"Saga is {saga?.CurrentState ?? "missing"}, expected {state}");
            await Task.Delay(100);
        }
    }

    private static async Task Eventually(Func<Task<bool>> condition, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {expected}");
            await Task.Delay(100);
        }
    }

    private async Task<int> PaymentRequestsFor(Guid reservationId)
    {
        var queued = await api.PeekQueueAsync(Queues.RequestPayment);
        // One match per queued message, however many times the id appears inside it.
        return queued.Split("\"payload\":").Skip(1).Count(message => message.Contains(reservationId.ToString()));
    }

    /// <summary>Publishes and waits until the saga has finished with exactly this message.</summary>
    private async Task Deliver<T>(T message, Guid messageId) where T : class
    {
        await api.Services.GetRequiredService<IBus>().Publish(message, context => context.MessageId = messageId);
        await Eventually(async () =>
        {
            await using var scope = api.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<BookingDbContext>()
                .Set<InboxState>().AnyAsync(i => i.MessageId == messageId && i.Delivered != null);
        }, $"the saga to handle {typeof(T).Name}");
    }

    private static BookingStarted Started(Guid id) =>
        new(id, Show, "asha", 800_000, "INR", DateTimeOffset.UtcNow.AddMinutes(10));

    [Fact]
    public async Task A_booking_makes_the_saga_ask_for_payment()
    {
        var id = await Book();

        var saga = await SagaIn("AwaitingPayment", id);

        Assert.Equal(800_000, saga.AmountMinorUnits);
        await Eventually(async () => await PaymentRequestsFor(id) == 1, "a payment request in the queue");
    }

    [Fact]
    public async Task Cancelling_moves_the_saga_to_cancelled()
    {
        var buyer = As("asha");
        var response = await Hold(buyer, await FreshSeats(1));
        var id = (await response.Content.ReadFromJsonAsync<ReservationView>())!.Id;
        await SagaIn("AwaitingPayment", id);

        await buyer.DeleteAsync(response.Headers.Location);

        await SagaIn("Cancelled", id);
    }

    [Fact]
    public async Task A_cancellation_that_arrives_first_is_not_undone_by_the_late_start()
    {
        var id = Guid.NewGuid();

        await Deliver(new BookingCancelled(id), Guid.NewGuid());
        await Deliver(Started(id), Guid.NewGuid());

        await SagaIn("Cancelled", id);
        Assert.Equal(0, await PaymentRequestsFor(id));
    }

    [Fact]
    public async Task A_message_delivered_twice_is_handled_once()
    {
        Guid id = Guid.NewGuid(), messageId = Guid.NewGuid();

        await Deliver(Started(id), messageId);
        await Eventually(async () => await PaymentRequestsFor(id) == 1, "a payment request in the queue");
        await api.Services.GetRequiredService<IBus>().Publish(Started(id), context => context.MessageId = messageId);
        await Task.Delay(2000); // nothing should happen, so there is nothing to wait for

        Assert.Equal(1, await PaymentRequestsFor(id));
    }

    [Fact]
    public async Task A_broker_outage_does_not_stop_bookings_and_keeps_the_message()
    {
        var offline = new BookingApi { RabbitMqAddress = "amqp://127.0.0.1:1/" }; // nothing listens there
        try
        {
            var map = await offline.Catalog.CreateClient().GetFromJsonAsync<SeatMap>($"/events/{Show}/seats");
            var client = offline.CreateClient();
            client.DefaultRequestHeaders.Add("X-Customer-Id", "asha");

            var response = await Hold(client, [map!.Sections[0].Seats[0].SeatId]);

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            await using var scope = offline.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
            var waiting = await db.Set<OutboxMessage>().SingleAsync();
            Assert.Contains(nameof(BookingStarted), waiting.MessageType);
        }
        finally
        {
            await ((IAsyncLifetime)offline).DisposeAsync();
        }
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("connection refused");
    }
}

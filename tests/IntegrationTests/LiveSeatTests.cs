using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging.Abstractions;
using Ticketing.Booking.Domain;
using Ticketing.Booking.Features;
using Ticketing.Booking.Realtime;
using Ticketing.EventCatalog.Data;
using Ticketing.FakePsp;

namespace Ticketing.IntegrationTests;

/// <summary>A browser looking at an event: it joins the event's group and writes down what it hears.</summary>
public sealed class Watcher : IAsyncDisposable
{
    private readonly HubConnection _connection;

    public ConcurrentQueue<SeatsChanged> Heard { get; } = new();

    public Watcher(PurchaseSystem system, string? customer = "watcher")
    {
        var booking = system.Booking;
        _connection = new HubConnectionBuilder()
            .WithUrl(new Uri(booking.Server.BaseAddress, SeatsHub.Path), options =>
            {
                // The test server has no real network: use long polling over its in-memory handler.
                options.HttpMessageHandlerFactory = _ => booking.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                if (customer is not null)
                    options.AccessTokenProvider = () => Task.FromResult<string?>(TestAuth.Token(booking.Services, customer));
            })
            .Build();
        _connection.On<SeatsChanged>(SeatsHub.Method, Heard.Enqueue);
    }

    public Task StartAsync() => _connection.StartAsync();

    public Task WatchAsync(Guid eventId) => _connection.InvokeAsync("Watch", eventId);

    public Task UnwatchAsync(Guid eventId) => _connection.InvokeAsync("Unwatch", eventId);

    public async Task<SeatsChanged> NextWhereAsync(Func<SeatsChanged, bool> match, string what)
    {
        SeatsChanged? found = null;
        await TestBroker.Eventually(() => Task.FromResult((found = Heard.FirstOrDefault(match)) is not null), what);
        return found!;
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}

public sealed class LiveSeatTests : IClassFixture<PurchaseSystem>
{
    private static readonly Guid Show = CatalogSeeder.RockNightId;
    private readonly PurchaseSystem system;

    public LiveSeatTests(PurchaseSystem system)
    {
        this.system = system;
        system.Payment.Psp.Behaviour = new PspBehaviour { DropWebhookRate = 1 };
    }

    private async Task<Watcher> Watching(Guid eventId)
    {
        var watcher = new Watcher(system);
        await watcher.StartAsync();
        await watcher.WatchAsync(eventId);
        return watcher;
    }

    [Fact]
    public async Task A_watcher_hears_when_seats_are_held()
    {
        await using var watcher = await Watching(Show);
        var seats = await system.FreshSeats(2);

        await system.Book("asha", seats);

        var message = await watcher.NextWhereAsync(m => m.State == SeatState.Held && m.SeatIds.Contains(seats[0]), "a held message");
        Assert.Equal(Show, message.EventId);
        Assert.Equivalent(seats, message.SeatIds);
    }

    [Fact]
    public async Task A_paid_booking_ends_with_the_seats_announced_as_sold()
    {
        await using var watcher = await Watching(Show);
        var seats = await system.FreshSeats(1);

        var reservation = await system.Book("asha", seats);
        await system.Ends(reservation.Id, "Confirmed", ReservationStatus.Confirmed);

        await watcher.NextWhereAsync(m => m.State == SeatState.Held && m.SeatIds.Contains(seats[0]), "a held message");
        await watcher.NextWhereAsync(m => m.State == SeatState.Sold && m.SeatIds.Contains(seats[0]), "a sold message");
    }

    [Fact]
    public async Task Cancelling_announces_the_seats_as_free_again()
    {
        await using var watcher = await Watching(Show);
        var seats = await system.FreshSeats(1);
        var buyer = system.As("asha");
        // Slow payment, so there is time to cancel.
        system.Payment.Psp.Behaviour = new PspBehaviour { DropWebhookRate = 1, LatencyMs = 3000 };
        try
        {
            var reservation = await system.Book("asha", seats);

            var cancelled = await buyer.DeleteAsync($"/bookings/{reservation.Id}");

            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
            await watcher.NextWhereAsync(m => m.State == SeatState.Released && m.SeatIds.Contains(seats[0]), "a released message");
        }
        finally
        {
            system.Payment.Psp.Behaviour = new PspBehaviour { DropWebhookRate = 1 };
        }
    }

    [Fact]
    public async Task Someone_watching_another_event_hears_nothing()
    {
        await using var elsewhere = await Watching(Guid.NewGuid());
        await using var here = await Watching(Show);
        var seats = await system.FreshSeats(1);

        await system.Book("asha", seats);

        await here.NextWhereAsync(m => m.State == SeatState.Held, "a held message for the right event");
        Assert.Empty(elsewhere.Heard);
    }

    [Fact]
    public async Task Someone_who_stopped_watching_hears_nothing_more()
    {
        await using var watcher = await Watching(Show);
        await watcher.UnwatchAsync(Show);
        var seats = await system.FreshSeats(1);

        await system.Book("asha", seats);
        await Task.Delay(1500); // nothing should arrive, so there is nothing to wait for

        Assert.Empty(watcher.Heard);
    }

    [Fact]
    public async Task A_connection_needs_a_token()
    {
        await using var anonymous = new Watcher(system, customer: null);

        await Assert.ThrowsAnyAsync<HttpRequestException>(anonymous.StartAsync);
    }

    [Fact]
    public async Task One_connection_can_watch_only_a_few_events()
    {
        await using var watcher = await Watching(Guid.NewGuid());
        for (var i = 1; i < SeatsHub.MaxWatched; i++)
            await watcher.WatchAsync(Guid.NewGuid());

        var tooMany = await Assert.ThrowsAsync<HubException>(() => watcher.WatchAsync(Guid.NewGuid()));

        Assert.Contains("at most", tooMany.Message);
    }

    [Fact]
    public async Task A_failing_push_never_breaks_a_booking()
    {
        var notifier = new SignalRSeatNotifier(new BrokenHub(), NullLogger<SignalRSeatNotifier>.Instance);

        await notifier.ChangedAsync(Show, [Guid.NewGuid()], SeatState.Held); // must not throw
    }

    private sealed class BrokenHub : IHubContext<SeatsHub>
    {
        public IHubClients Clients => new BrokenClients();
        public IGroupManager Groups => throw new NotSupportedException();

        private sealed class BrokenClients : IHubClients
        {
            public IClientProxy All => throw new InvalidOperationException("push failed");
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => All;
            public IClientProxy Client(string connectionId) => All;
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => All;
            public IClientProxy Group(string groupName) => All;
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => All;
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => All;
            public IClientProxy User(string userId) => All;
            public IClientProxy Users(IReadOnlyList<string> userIds) => All;
        }
    }
}

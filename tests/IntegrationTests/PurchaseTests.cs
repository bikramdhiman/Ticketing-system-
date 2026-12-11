using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ticketing.Booking.Data;
using Ticketing.Booking.Domain;
using Ticketing.Booking.Features;
using Ticketing.Booking.Infrastructure;
using Ticketing.EventCatalog.Data;
using Ticketing.EventCatalog.Features;
using Ticketing.FakePsp;
using Ticketing.Payment.Domain;

namespace Ticketing.IntegrationTests;

/// <summary>Booking, Payment and the fake provider together on one virtual host.</summary>
public class PurchaseSystem : IAsyncLifetime
{
    private static readonly Guid Show = CatalogSeeder.RockNightId;
    private int _nextSeat;

    public PurchaseSystem() : this(null) { }

    protected PurchaseSystem(TimeSpan? holdDuration)
    {
        Booking = new BookingApi { HoldDuration = holdDuration };
        Payment = new PaymentApi { SharedVirtualHost = Booking.VirtualHost };
    }

    public static PurchaseSystem WithShortHolds(TimeSpan hold) => new(hold);

    public BookingApi Booking { get; }
    public PaymentApi Payment { get; }

    public async Task InitializeAsync()
    {
        await Booking.InitializeAsync();
        await Payment.InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await ((IAsyncLifetime)Payment).DisposeAsync();
        await ((IAsyncLifetime)Booking).DisposeAsync();
    }

    public HttpClient As(string customer)
    {
        var client = Booking.CreateClient();
        client.DefaultRequestHeaders.Add("X-Customer-Id", customer);
        return client;
    }

    public async Task<List<Guid>> FreshSeats(int count)
    {
        var map = await Booking.Catalog.CreateClient().GetFromJsonAsync<SeatMap>($"/events/{Show}/seats");
        var start = Interlocked.Add(ref _nextSeat, count) - count;
        return [.. map!.Sections.SelectMany(s => s.Seats).Select(s => s.SeatId).Skip(start).Take(count)];
    }

    public Task<HttpResponseMessage> Hold(string customer, IEnumerable<Guid> seats) =>
        As(customer).PostAsJsonAsync("/bookings", new HoldSeatsRequest(Show, [.. seats]));

    public async Task<ReservationView> Book(string customer, IEnumerable<Guid> seats)
    {
        var response = await Hold(customer, seats);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ReservationView>())!;
    }

    /// <summary>Waits for the saga, then checks what the buyer sees.</summary>
    public async Task Ends(Guid reservationId, string sagaState, ReservationStatus status)
    {
        string? saga = null, reservation = null;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (saga != sagaState || reservation != status.ToString())
        {
            Assert.True(DateTime.UtcNow < deadline,
                $"Saga is {saga ?? "missing"} and reservation {reservation}, expected {sagaState} and {status}");
            await Task.Delay(100);
            await using var scope = Booking.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
            saga = (await db.BookingStates.AsNoTracking().SingleOrDefaultAsync(s => s.CorrelationId == reservationId))
                ?.CurrentState;
            reservation = (await db.Reservations.AsNoTracking().SingleAsync(r => r.Id == reservationId))
                .Status.ToString();
        }
    }

    public async Task<List<Ticket>> TicketsFor(IReadOnlyCollection<Guid> seats)
    {
        await using var scope = Booking.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BookingDbContext>()
            .Tickets.AsNoTracking().Where(t => seats.Contains(t.SeatId)).ToListAsync();
    }
}

public sealed class PurchaseTests : IClassFixture<PurchaseSystem>
{
    private static readonly PspBehaviour Works = new() { DropWebhookRate = 1 };
    private static readonly PspBehaviour Slow = Works with { LatencyMs = 2000 };
    private readonly PurchaseSystem system;

    public PurchaseTests(PurchaseSystem system)
    {
        this.system = system;
        system.Payment.Psp.Behaviour = Works;
    }

    [Fact]
    public async Task A_paid_booking_gets_tickets_and_the_seats_stay_sold()
    {
        var seats = await system.FreshSeats(2);

        var reservation = await system.Book("asha", seats);

        await system.Ends(reservation.Id, "Confirmed", ReservationStatus.Confirmed);
        Assert.Equal(2, (await system.TicketsFor(seats)).Count);
        Assert.Equal(reservation.TotalMinorUnits, (await system.Payment.PaymentFor(reservation.Id))!.AmountMinorUnits);
        // The temporary hold is gone; the Tickets table is what refuses the next buyer.
        Assert.Equal(HttpStatusCode.Conflict, (await system.Hold("ravi", [seats[0]])).StatusCode);
    }

    [Fact]
    public async Task The_database_itself_refuses_a_second_ticket_for_a_seat()
    {
        var seat = (await system.FreshSeats(1))[0];
        Ticket For(string customer) => new()
        {
            ReservationId = Guid.NewGuid(), EventId = CatalogSeeder.RockNightId, SeatId = seat,
            CustomerId = customer, IssuedAt = DateTimeOffset.UtcNow
        };
        await using var scope = system.Booking.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        db.Tickets.Add(For("asha"));
        await db.SaveChangesAsync();
        db.Tickets.Add(For("ravi"));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task A_declined_payment_frees_the_seats()
    {
        system.Payment.Psp.Behaviour = Works with { DeclineRate = 1 };
        var seats = await system.FreshSeats(1);

        var reservation = await system.Book("asha", seats);

        await system.Ends(reservation.Id, "Declined", ReservationStatus.PaymentFailed);
        Assert.Empty(await system.TicketsFor(seats));
        system.Payment.Psp.Behaviour = Works;
        await TestBroker.Eventually(
            async () => (await system.Hold("ravi", seats)).StatusCode == HttpStatusCode.Created, "the seat to be free");
    }

    [Fact]
    public async Task If_Redis_forgets_a_hold_the_seat_is_still_sold_once_and_the_loser_refunded()
    {
        system.Payment.Psp.Behaviour = Slow;
        var seats = await system.FreshSeats(1);
        var first = await system.Book("asha", seats);
        // As if Redis restarted: the hold is lost while Asha is still paying.
        await system.Booking.Services.GetRequiredService<SeatHolds>()
            .ReleaseAsync(CatalogSeeder.RockNightId, seats, first.Id);
        var second = await system.Book("ravi", seats);

        Guid[] both = [first.Id, second.Id];
        await TestBroker.Eventually(async () =>
        {
            var payments = await Task.WhenAll(both.Select(system.Payment.PaymentFor));
            return payments.Count(p => p?.Status == PaymentStatus.Refunded) == 1;
        }, "one of the two payments to be refunded");

        var ticket = Assert.Single(await system.TicketsFor(seats));
        var loser = ticket.ReservationId == first.Id ? second.Id : first.Id;
        await system.Ends(ticket.ReservationId, "Confirmed", ReservationStatus.Confirmed);
        await system.Ends(loser, "Refunded", ReservationStatus.Rejected);
        Assert.Equal(PaymentStatus.Refunded, (await system.Payment.PaymentFor(loser))!.Status);
    }

    [Fact]
    public async Task Cancelling_while_the_payment_is_on_its_way_refunds_it()
    {
        system.Payment.Psp.Behaviour = Slow;
        var seats = await system.FreshSeats(1);
        var reservation = await system.Book("asha", seats);
        await TestBroker.Eventually(
            async () => await system.Payment.PaymentFor(reservation.Id) is not null, "the charge to start");

        var cancel = await system.As("asha").DeleteAsync($"/bookings/{reservation.Id}");

        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        await system.Ends(reservation.Id, "Refunded", ReservationStatus.Cancelled);
        Assert.Equal(PaymentStatus.Refunded, (await system.Payment.PaymentFor(reservation.Id))!.Status);
        Assert.Empty(await system.TicketsFor(seats));
    }
}

public sealed class ExpiryTests
{
    [Fact]
    public async Task An_overdue_booking_expires_and_a_payment_arriving_later_is_refunded()
    {
        var system = PurchaseSystem.WithShortHolds(TimeSpan.FromSeconds(1));
        try
        {
            await system.InitializeAsync();
            system.Payment.Psp.Behaviour = new PspBehaviour { LatencyMs = 4000, DropWebhookRate = 1 };
            var seats = await system.FreshSeats(1);
            var reservation = await system.Book("asha", seats);

            await system.Ends(reservation.Id, "Refunded", ReservationStatus.Expired);

            Assert.Equal(PaymentStatus.Refunded, (await system.Payment.PaymentFor(reservation.Id))!.Status);
            Assert.Empty(await system.TicketsFor(seats));
        }
        finally
        {
            await system.DisposeAsync();
        }
    }
}

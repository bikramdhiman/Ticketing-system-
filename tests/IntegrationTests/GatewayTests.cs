using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Ticketing.Booking.Domain;
using Ticketing.Booking.Features;
using Ticketing.Contracts;
using Ticketing.EventCatalog.Data;
using Ticketing.Gateway;
using Ticketing.Notification;
using Ticketing.Payment.Features;
using Yarp.ReverseProxy.Forwarder;

namespace Ticketing.IntegrationTests;

/// <summary>The real Notification service, sending to the local test inbox (smtp4dev).</summary>
public sealed class NotificationApi(string virtualHost) : WebApplicationFactory<BookingConfirmedConsumer>
{
    private static readonly HttpClient Inbox = new() { BaseAddress = new Uri("http://127.0.0.1:5080/") };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:RabbitMq", TestBroker.ConnectionString(virtualHost));
        builder.UseSetting("Notification:KeyPrefix", virtualHost);
        builder.ConfigureTestServices(services =>
            services.Configure<MassTransitHostOptions>(options => options.WaitUntilStarted = true));
    }

    public static async Task<int> EmailsTo(string customer)
    {
        var page = await Inbox.GetFromJsonAsync<JsonElement>($"api/Messages?searchTerms={customer}&pageSize=20");
        return page.GetProperty("results").GetArrayLength();
    }
}

/// <summary>Every service, reached through the gateway as a client would reach them.</summary>
public class WholeSystem : IAsyncLifetime
{
    private NotificationApi? _notification;
    private WebApplicationFactory<GatewayApp>? _gateway;

    public PurchaseSystem Purchase { get; } = new();

    public NotificationApi Notification => _notification!;

    public async Task InitializeAsync()
    {
        await Purchase.InitializeAsync();
        _notification = new NotificationApi(Purchase.Booking.VirtualHost);
        _ = _notification.Services; // start it now, so its queue exists
        _gateway = NewGateway(perBuyer: 100);
    }

    public WebApplicationFactory<GatewayApp> NewGateway(int perBuyer) =>
        new WebApplicationFactory<GatewayApp>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("RateLimits:PerBuyer", perBuyer.ToString());
            builder.UseSetting("RateLimits:WindowSeconds", "60");
            // Forward to the in-memory services instead of over the network.
            builder.ConfigureTestServices(services => services.AddSingleton<IForwarderHttpClientFactory>(
                new InMemory(cluster => cluster switch
                {
                    "catalog" => Purchase.Booking.Catalog.Server.CreateHandler(),
                    "booking" => Purchase.Booking.Server.CreateHandler(),
                    _ => Purchase.Payment.Server.CreateHandler()
                })));
        });

    public async Task<HttpClient> SignedIn(string customer, WebApplicationFactory<GatewayApp>? gateway = null)
    {
        var client = (gateway ?? _gateway!).CreateClient();
        var response = await client.PostAsJsonAsync("/auth/token", new TokenRequest(customer));
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<TokenResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    public HttpClient Anonymous() => _gateway!.CreateClient();

    public async Task DisposeAsync()
    {
        await _gateway!.DisposeAsync();
        await _notification!.DisposeAsync();
        await ((IAsyncLifetime)Purchase).DisposeAsync();
    }

    private sealed class InMemory(Func<string, HttpMessageHandler> handlerFor) : IForwarderHttpClientFactory
    {
        public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) =>
            new(handlerFor(context.ClusterId));
    }
}

public sealed class GatewayTests(WholeSystem system) : IClassFixture<WholeSystem>
{
    private static readonly Guid Show = CatalogSeeder.RockNightId;

    private static string NewCustomer() => $"buyer-{Guid.NewGuid():N}";

    private async Task<HoldSeatsRequest> OneSeat() => new(Show, await system.Purchase.FreshSeats(1));

    [Fact]
    public async Task A_purchase_through_the_gateway_ends_with_tickets_and_one_email()
    {
        var customer = NewCustomer();
        var client = await system.SignedIn(customer);

        var booked = await client.PostAsJsonAsync("/bookings", await OneSeat());
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var reservation = (await booked.Content.ReadFromJsonAsync<ReservationView>())!;
        await system.Purchase.Ends(reservation.Id, "Confirmed", ReservationStatus.Confirmed);

        var payment = await client.GetFromJsonAsync<PaymentView>($"/payments/{reservation.Id}");
        Assert.Equal("Succeeded", payment!.Status);
        await TestBroker.Eventually(async () => await NotificationApi.EmailsTo(customer) == 1, "a confirmation email");

        // The same news again, as a new message: nothing more is sent.
        await system.Notification.Services.GetRequiredService<IBus>()
            .Publish(new BookingConfirmed(reservation.Id, customer));
        await Task.Delay(2000); // nothing should happen, so there is nothing to wait for
        Assert.Equal(1, await NotificationApi.EmailsTo(customer));
    }

    [Fact]
    public async Task Browsing_is_open_but_booking_and_payments_need_a_token()
    {
        var anonymous = system.Anonymous();

        var events = await anonymous.GetAsync("/events");
        var booking = await anonymous.PostAsJsonAsync("/bookings", await OneSeat());
        var payment = await anonymous.GetAsync($"/payments/{Guid.NewGuid()}");
        var badName = await anonymous.PostAsJsonAsync("/auth/token", new TokenRequest("Not Allowed\n"));

        Assert.Equal(HttpStatusCode.OK, events.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, booking.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, payment.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badName.StatusCode);
    }

    [Fact]
    public async Task One_buyer_asking_too_often_is_slowed_down_and_others_are_not()
    {
        await using var gateway = system.NewGateway(perBuyer: 2);
        var eager = await system.SignedIn(NewCustomer(), gateway);
        var other = await system.SignedIn(NewCustomer(), gateway);
        var nothing = new HoldSeatsRequest(Show, []); // refused by Booking, but still counted

        Assert.Equal(HttpStatusCode.BadRequest, (await eager.PostAsJsonAsync("/bookings", nothing)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await eager.PostAsJsonAsync("/bookings", nothing)).StatusCode);
        var third = await eager.PostAsJsonAsync("/bookings", nothing);

        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.NotNull(third.Headers.RetryAfter);
        Assert.Equal(HttpStatusCode.BadRequest, (await other.PostAsJsonAsync("/bookings", nothing)).StatusCode);
    }

    [Fact]
    public async Task Services_report_health_and_business_metrics()
    {
        var client = await system.SignedIn(NewCustomer());
        await client.PostAsJsonAsync("/bookings", await OneSeat());
        var booking = system.Purchase.Booking.CreateClient();

        Assert.Equal("Healthy", await system.Anonymous().GetStringAsync("/health"));
        await TestBroker.Eventually(
            async () => (await booking.GetStringAsync("/metrics")).Contains("ticketing_bookings_total"),
            "the booking counter in /metrics");
    }
}

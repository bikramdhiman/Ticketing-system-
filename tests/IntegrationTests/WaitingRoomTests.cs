using System.Net;
using Microsoft.AspNetCore.Hosting;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ticketing.Booking.Data;
using Ticketing.Booking.Features;
using Ticketing.EventCatalog.Data;
using Ticketing.Gateway;
using Ticketing.ServiceDefaults;

namespace Ticketing.IntegrationTests;

/// <summary>The real gateway with the real local Redis, a line of its own, and a door that opens only when told to.</summary>
public sealed class QueueGateway : IAsyncDisposable
{
    public static readonly Guid Hot = Guid.NewGuid();

    private readonly WebApplicationFactory<GatewayApp> _factory;

    public QueueGateway(int perInterval = 2, string interval = "00:10:00", string redis = "", Guid? protectedEvent = null)
    {
        _factory = new WebApplicationFactory<GatewayApp>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("WaitingRoom:ProtectedEvents:0", (protectedEvent ?? Hot).ToString());
            builder.UseSetting("WaitingRoom:KeyPrefix", $"wr-test-{Guid.NewGuid():N}");
            builder.UseSetting("WaitingRoom:AdmitPerInterval", perInterval.ToString());
            builder.UseSetting("WaitingRoom:AdmitInterval", interval);
            builder.UseSetting("WaitingRoom:AdmissionLifetime", "00:00:30");
            builder.UseSetting("ConnectionStrings:Redis", redis.Length > 0 ? redis
                : Environment.GetEnvironmentVariable("TEST_REDIS_CONNECTION") ?? "127.0.0.1:6379");
        });
    }

    public WaitingRoom Room => _factory.Services.GetRequiredService<WaitingRoom>();

    public IConfiguration Configuration => _factory.Services.GetRequiredService<IConfiguration>();

    public async Task<HttpClient> SignedIn(string customer)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/token", new TokenRequest(customer));
        client.DefaultRequestHeaders.Authorization = new("Bearer", (await response.Content.ReadFromJsonAsync<TokenResponse>())!.Token);
        return client;
    }

    public async Task<QueueStatus> Join(string customer, Guid? eventId = null)
    {
        var response = await (await SignedIn(customer)).PostAsync($"/queue/{eventId ?? Hot}", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QueueStatus>())!;
    }

    public async Task<QueueStatus> Status(string customer, Guid? eventId = null) =>
        (await (await SignedIn(customer)).GetFromJsonAsync<QueueStatus>($"/queue/{eventId ?? Hot}"))!;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}

public sealed class WaitingRoomTests
{
    private static string Name(string who) => $"{who}-{Guid.NewGuid():N}"[..30];

    [Fact]
    public async Task People_are_placed_in_the_order_they_arrive()
    {
        await using var gateway = new QueueGateway();
        var people = Enumerable.Range(1, 5).Select(i => Name($"p{i}")).ToList();

        var positions = new List<long?>();
        foreach (var person in people)
            positions.Add((await gateway.Join(person)).Position);

        Assert.Equal<long?>([1, 2, 3, 4, 5], positions);
    }

    [Fact]
    public async Task Joining_again_or_reloading_keeps_the_place_and_never_gives_a_second_one()
    {
        await using var gateway = new QueueGateway();
        var (first, second) = (Name("first"), Name("second"));
        await gateway.Join(first);
        await gateway.Join(second);

        var again = await gateway.Join(first);
        await gateway.Join(first);

        Assert.Equal(1, again.Position);
        Assert.Equal(2, (await gateway.Status(second)).Position);
    }

    [Fact]
    public async Task Only_the_set_number_get_in_each_time_and_in_order()
    {
        await using var gateway = new QueueGateway(perInterval: 2);
        var people = Enumerable.Range(1, 5).Select(i => Name($"p{i}")).ToList();
        foreach (var person in people)
            await gateway.Join(person);

        var admitted = await gateway.Room.AdmitNextAsync(QueueGateway.Hot);

        Assert.Equal(2, admitted);
        Assert.Equal("admitted", (await gateway.Status(people[0])).State);
        Assert.Equal("admitted", (await gateway.Status(people[1])).State);
        // Everyone else moved up, still in order.
        var waiting = await Task.WhenAll(people.Skip(2).Select(p => gateway.Status(p)));
        Assert.All(waiting, s => Assert.Equal("waiting", s.State));
        Assert.Equal<long?>([1, 2, 3], waiting.Select(s => s.Position));
    }

    [Fact]
    public async Task The_wait_estimate_follows_the_pace_of_the_door()
    {
        await using var gateway = new QueueGateway(perInterval: 2, interval: "00:00:05");
        var people = Enumerable.Range(1, 5).Select(i => Name($"p{i}")).ToList();
        foreach (var person in people)
            await gateway.Join(person);

        var last = await gateway.Status(people[4]);

        // Position 5 at 2 per round is the third round of 5 seconds, unless the timer has already let two in.
        Assert.Contains(last.EstimatedSeconds, new long?[] { 15, 10 });
    }

    [Fact]
    public async Task The_door_opens_by_itself_on_its_timer()
    {
        await using var gateway = new QueueGateway(perInterval: 5, interval: "00:00:00.200");
        var person = Name("early");
        await gateway.Join(person);

        await TestBroker.Eventually(async () => (await gateway.Status(person)).State == "admitted", "being let in");
    }

    [Fact]
    public async Task An_admitted_person_who_joins_again_is_not_queued_again()
    {
        await using var gateway = new QueueGateway();
        var person = Name("again");
        await gateway.Join(person);
        await gateway.Room.AdmitNextAsync(QueueGateway.Hot);

        var rejoined = await gateway.Join(person);

        Assert.Equal("admitted", rejoined.State);
        Assert.Equal(0, await gateway.Room.AdmitNextAsync(QueueGateway.Hot)); // nobody is left in the line
    }

    [Fact]
    public async Task Leaving_gives_up_the_place_and_those_behind_move_up()
    {
        await using var gateway = new QueueGateway();
        var (a, b, c) = (Name("a"), Name("b"), Name("c"));
        await gateway.Join(a);
        await gateway.Join(b);
        await gateway.Join(c);

        var response = await (await gateway.SignedIn(b)).DeleteAsync($"/queue/{QueueGateway.Hot}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("not-queued", (await gateway.Status(b)).State);
        Assert.Equal(2, (await gateway.Status(c)).Position);
    }

    [Fact]
    public async Task An_event_without_a_waiting_room_is_simply_open()
    {
        await using var gateway = new QueueGateway();

        var status = await gateway.Join(Name("fan"), eventId: Guid.NewGuid());

        Assert.Equal("open", status.State);
    }

    [Fact]
    public async Task Somebody_not_signed_in_cannot_join()
    {
        await using var gateway = new QueueGateway();
        using var factory = new WebApplicationFactory<GatewayApp>();

        var response = await factory.CreateClient().PostAsync($"/queue/{QueueGateway.Hot}", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Without_Redis_the_waiting_room_says_so_and_the_rest_of_the_gateway_still_works()
    {
        await using var gateway = new QueueGateway(redis: "127.0.0.1:1,connectTimeout=300,abortConnect=false");
        var client = await gateway.SignedIn(Name("fan"));

        var response = await client.PostAsync($"/queue/{QueueGateway.Hot}", null);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task A_pass_is_for_one_customer_and_one_event_and_nobody_else()
    {
        await using var gateway = new QueueGateway();
        var (asha, ravi) = (Name("asha"), Name("ravi"));
        var other = Guid.NewGuid();
        var pass = Admission.Create(gateway.Configuration, asha, QueueGateway.Hot, TimeSpan.FromMinutes(1));

        Assert.True(await Admission.IsValidAsync(gateway.Configuration, pass, asha, QueueGateway.Hot));
        Assert.False(await Admission.IsValidAsync(gateway.Configuration, pass, ravi, QueueGateway.Hot)); // handed on
        Assert.False(await Admission.IsValidAsync(gateway.Configuration, pass, asha, other));            // another event
        Assert.False(await Admission.IsValidAsync(gateway.Configuration, pass[..^3] + "abc", asha, QueueGateway.Hot)); // edited
        Assert.False(await Admission.IsValidAsync(gateway.Configuration, null, asha, QueueGateway.Hot));
        Assert.False(await Admission.IsValidAsync(gateway.Configuration, "not a token", asha, QueueGateway.Hot));
    }

    [Fact]
    public async Task A_pass_runs_out()
    {
        await using var gateway = new QueueGateway();
        var customer = Name("slow");
        var old = Admission.Create(gateway.Configuration, customer, QueueGateway.Hot, TimeSpan.FromSeconds(-60));

        Assert.False(await Admission.IsValidAsync(gateway.Configuration, old, customer, QueueGateway.Hot));
    }

    [Fact]
    public async Task A_sign_in_token_is_not_a_pass()
    {
        await using var gateway = new QueueGateway();
        var customer = Name("sneaky");
        var signIn = Identity.CreateToken(gateway.Configuration, customer, TimeSpan.FromMinutes(5));

        Assert.False(await Admission.IsValidAsync(gateway.Configuration, signIn, customer, QueueGateway.Hot));
    }

    [Fact]
    public async Task The_pass_from_the_queue_is_made_for_that_person_and_runs_out_with_the_admission()
    {
        await using var gateway = new QueueGateway();
        var person = Name("fan");
        await gateway.Join(person);
        await gateway.Room.AdmitNextAsync(QueueGateway.Hot);

        var status = await gateway.Status(person);

        Assert.True(await Admission.IsValidAsync(gateway.Configuration, status.Pass, person, QueueGateway.Hot));
        Assert.False(await Admission.IsValidAsync(gateway.Configuration, status.Pass, Name("other"), QueueGateway.Hot));
    }
}

/// <summary>Booking is the one place every purchase passes through, so it is where the pass is checked.</summary>
public sealed class AdmissionEnforcementTests(PurchaseSystem system) : IClassFixture<PurchaseSystem>
{
    private static readonly Guid Show = CatalogSeeder.RockNightId;

    private WebApplicationFactory<BookingDbContext> Protected() => system.Booking.WithWebHostBuilder(builder =>
        builder.UseSetting("WaitingRoom:ProtectedEvents:0", Show.ToString()));

    private static IConfiguration Config(WebApplicationFactory<BookingDbContext> factory) =>
        factory.Services.GetRequiredService<IConfiguration>();

    private static async Task<HttpResponseMessage> Hold(
        WebApplicationFactory<BookingDbContext> factory, string customer, Guid seat, string? pass)
    {
        var client = factory.CreateClient().SignIn(factory.Services, customer);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/bookings")
        {
            Content = JsonContent.Create(new HoldSeatsRequest(Show, [seat]))
        };
        if (pass is not null)
            request.Headers.Add(Admission.Header, pass);
        return await client.SendAsync(request);
    }

    private async Task<Guid> Seat() => (await system.FreshSeats(1))[0];

    [Fact]
    public async Task Without_a_pass_a_protected_event_cannot_be_booked_and_nothing_is_held()
    {
        await using var booking = Protected();
        var seat = await Seat();

        var response = await Hold(booking, "asha", seat, pass: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains(Admission.RequiredCode, await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, (await system.Hold("ravi", [seat])).StatusCode); // the seat was never held
    }

    [Fact]
    public async Task With_the_customers_own_pass_the_booking_goes_through()
    {
        await using var booking = Protected();
        var pass = Admission.Create(Config(booking), "asha", Show, TimeSpan.FromMinutes(1));

        var response = await Hold(booking, "asha", await Seat(), pass);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Somebody_elses_pass_a_pass_for_another_event_and_a_run_out_pass_are_all_refused()
    {
        await using var booking = Protected();
        var config = Config(booking);
        var theirs = Admission.Create(config, "ravi", Show, TimeSpan.FromMinutes(1));
        var elsewhere = Admission.Create(config, "asha", Guid.NewGuid(), TimeSpan.FromMinutes(1));
        var old = Admission.Create(config, "asha", Show, TimeSpan.FromSeconds(-60));

        foreach (var pass in new[] { theirs, elsewhere, old, "garbage" })
            Assert.Equal(HttpStatusCode.Forbidden, (await Hold(booking, "asha", await Seat(), pass)).StatusCode);
    }

    [Fact]
    public async Task An_event_that_is_not_protected_needs_no_pass()
    {
        Assert.Equal(HttpStatusCode.Created, (await system.Hold("asha", await system.FreshSeats(1))).StatusCode);
    }

    [Fact]
    public async Task The_assistant_cannot_be_used_to_skip_the_queue_but_passes_the_customers_pass_along()
    {
        await using var booking = Protected();
        var seats = await system.FreshSeats(2);
        var model = new ScriptedModel(
            _ => ScriptedModel.Call("propose_booking", new { eventId = Show, seatIds = seats }),
            _ => ScriptedModel.Say("Please confirm."));
        await using var api = new AssistantApi(system, model, booking: booking);
        var client = api.As("asha");
        var reply = (await (await client.PostAsJsonAsync("/assistant/chat",
            new Ticketing.Assistant.ChatRequest(null, "two seats"))).Content.ReadFromJsonAsync<Ticketing.Assistant.ChatReply>())!;
        var url = $"/assistant/proposals/{reply.Proposal!.ProposalId}/confirm";

        var withoutPass = await client.PostAsync(url, null);
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add(Admission.Header, Admission.Create(Config(booking), "asha", Show, TimeSpan.FromMinutes(1)));
        var withPass = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, withoutPass.StatusCode);
        Assert.Equal(HttpStatusCode.Created, withPass.StatusCode);
    }
}

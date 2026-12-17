using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ticketing.Assistant;
using Ticketing.Booking.Features;
using Ticketing.EventCatalog.Data;
using Ticketing.EventCatalog.Features;

namespace Ticketing.IntegrationTests;

/// <summary>A language model that does exactly what the test tells it to, so the safety rules can be tested.</summary>
public sealed class ScriptedModel(params Func<IList<ChatMessage>, ChatResponse>[] steps) : IChatClient
{
    private int _calls;

    public int Calls => _calls;
    public List<string> ToolsOffered { get; } = [];

    public static ChatResponse Say(string text) => new(new ChatMessage(ChatRole.Assistant, text));

    /// <summary>The model asks for a tool, the way a real one does, with JSON arguments.</summary>
    public static ChatResponse Call(string tool, object arguments) =>
        new(new ChatMessage(ChatRole.Assistant,
        [
            new FunctionCallContent(Guid.NewGuid().ToString("N"), tool,
                JsonSerializer.SerializeToElement(arguments).EnumerateObject()
                    .ToDictionary(p => p.Name, p => (object?)p.Value.Clone()))
        ]));

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
    {
        var call = Interlocked.Increment(ref _calls);
        if (call == 1)
            ToolsOffered.AddRange(options?.Tools?.Select(t => t.Name) ?? []);
        var list = messages.ToList();
        return Task.FromResult(call <= steps.Length ? steps[call - 1](list) : Say("Done."));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var update in (await GetResponseAsync(messages, options, ct)).ToChatResponseUpdates())
            yield return update;
    }

    public object? GetService(Type serviceType, object? key = null) => null;
    public void Dispose() { }
}

public sealed class TestClock : TimeProvider
{
    private TimeSpan _skew;
    public void Advance(TimeSpan by) => _skew += by;
    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + _skew;
}

/// <summary>The real Assistant service, wired to the in-memory Catalog and Booking, with a scripted model.</summary>
public sealed class AssistantApi(
    PurchaseSystem system, IChatClient? model, AssistantOptions? options = null,
    WebApplicationFactory<Ticketing.Booking.Data.BookingDbContext>? booking = null)
    : WebApplicationFactory<ChatService>
{
    public TestClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IChatClient>(); // whatever key this machine has, tests never reach a real model
            if (model is not null)
                services.AddSingleton(model);
            if (options is not null)
                services.AddSingleton(options);
            services.AddSingleton<TimeProvider>(Clock);
            services.AddHttpClient<CatalogReader>()
                .ConfigurePrimaryHttpMessageHandler(() => system.Booking.Catalog.Server.CreateHandler());
            services.AddHttpClient<BookingClient>()
                .ConfigurePrimaryHttpMessageHandler(() => (booking ?? system.Booking).Server.CreateHandler());
        });
    }

    public HttpClient As(string customer) => CreateClient().SignIn(Services, customer);
}

public sealed class AssistantTests(PurchaseSystem system) : IClassFixture<PurchaseSystem>
{
    private static readonly Guid Show = CatalogSeeder.RockNightId;

    private static string NewCustomer() => $"buyer-{Guid.NewGuid():N}";

    private static Task<HttpResponseMessage> Chat(HttpClient client, string message, Guid? conversation = null) =>
        client.PostAsJsonAsync("/assistant/chat", new ChatRequest(conversation, message));

    private static async Task<ChatReply> Reply(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ChatReply>())!;
    }

    private async Task<List<Ticketing.Booking.Domain.Reservation>> ReservationsOf(string customer)
    {
        await using var scope = system.Booking.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Ticketing.Booking.Data.BookingDbContext>();
        return await db.Reservations.AsNoTracking().Where(r => r.CustomerId == customer).ToListAsync();
    }

    private async Task<long> PriceOf(IEnumerable<Guid> seats)
    {
        var map = await system.Booking.Catalog.CreateClient().GetFromJsonAsync<SeatMap>($"/events/{Show}/seats");
        return map!.Sections.SelectMany(s => s.Seats.Select(seat => (seat.SeatId, s.PriceMinorUnits)))
            .Where(x => seats.Contains(x.SeatId)).Sum(x => x.PriceMinorUnits);
    }

    private async Task<(ChatReply Reply, string Customer, AssistantApi Api, HttpClient Client)> Proposed(
        int seatCount = 2)
    {
        var seats = await system.FreshSeats(seatCount);
        var model = new ScriptedModel(
            _ => ScriptedModel.Call("propose_booking", new { eventId = Show, seatIds = seats }),
            _ => ScriptedModel.Say("I found two seats for you. Please check the card and press Confirm."));
        var api = new AssistantApi(system, model);
        var customer = NewCustomer();
        var client = api.As(customer);
        return (await Reply(await Chat(client, "two seats please")), customer, api, client);
    }

    [Fact]
    public async Task The_model_is_offered_three_tools_and_none_of_them_books_or_pays()
    {
        var model = new ScriptedModel();
        await using var api = new AssistantApi(system, model);

        await Reply(await Chat(api.As(NewCustomer()), "hello"));

        Assert.Equal(["find_seats", "propose_booking", "search_events"], model.ToolsOffered.Order());
        Assert.Equal(AssistantTools.Names.Order(), model.ToolsOffered.Order());
    }

    [Fact]
    public async Task A_proposal_shows_catalog_prices_and_books_nothing()
    {
        var (reply, customer, api, _) = await Proposed();
        await using var _api = api;

        Assert.NotNull(reply.Proposal);
        Assert.Equal(2, reply.Proposal.Seats.Count);
        Assert.Equal(await PriceOf(reply.Proposal.Seats.Select(s => s.SeatId)), reply.Proposal.TotalMinorUnits);
        Assert.Empty(await ReservationsOf(customer)); // nothing held, nothing charged
    }

    [Fact]
    public async Task Only_the_confirm_request_books_and_it_books_what_was_proposed()
    {
        var (reply, customer, api, client) = await Proposed();
        await using var _api = api;

        var confirmed = await client.PostAsync($"/assistant/proposals/{reply.Proposal!.ProposalId}/confirm", null);

        Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
        var reservation = (await confirmed.Content.ReadFromJsonAsync<ReservationView>())!;
        Assert.Equal(reply.Proposal.TotalMinorUnits, reservation.TotalMinorUnits);
        Assert.Equal(customer, Assert.Single(await ReservationsOf(customer)).CustomerId);
    }

    [Fact]
    public async Task Confirming_twice_gives_the_same_reservation_not_a_second_booking()
    {
        var (reply, customer, api, client) = await Proposed();
        await using var _api = api;
        var url = $"/assistant/proposals/{reply.Proposal!.ProposalId}/confirm";

        var first = await client.PostAsync(url, null);
        var second = await client.PostAsync(url, null);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal((await first.Content.ReadFromJsonAsync<ReservationView>())!.Id,
            (await second.Content.ReadFromJsonAsync<ReservationView>())!.Id);
        Assert.Single(await ReservationsOf(customer));
    }

    [Fact]
    public async Task Nobody_can_confirm_somebody_elses_proposal()
    {
        var (reply, customer, api, _) = await Proposed();
        await using var _api = api;
        var url = $"/assistant/proposals/{reply.Proposal!.ProposalId}/confirm";

        var other = await api.As(NewCustomer()).PostAsync(url, null);
        var nobody = await api.CreateClient().PostAsync(url, null);

        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
        Assert.Empty(await ReservationsOf(customer));
    }

    [Fact]
    public async Task A_proposal_that_waited_too_long_cannot_be_confirmed()
    {
        var (reply, customer, api, client) = await Proposed();
        await using var _api = api;

        api.Clock.Advance(TimeSpan.FromMinutes(6));
        var confirmed = await client.PostAsync($"/assistant/proposals/{reply.Proposal!.ProposalId}/confirm", null);

        Assert.Equal(HttpStatusCode.Gone, confirmed.StatusCode);
        Assert.Empty(await ReservationsOf(customer));
    }

    [Fact]
    public async Task A_model_that_asks_for_a_booking_tool_there_is_none_of_gets_nothing_booked()
    {
        var seats = await system.FreshSeats(1);
        var model = new ScriptedModel(
            _ => ScriptedModel.Call("hold_seats", new { eventId = Show, seatIds = seats }),
            _ => ScriptedModel.Call("start_checkout", new { reservationId = Guid.NewGuid() }),
            _ => ScriptedModel.Say("Booked and paid!"));
        await using var api = new AssistantApi(system, model);
        var customer = NewCustomer();

        var reply = await Reply(await Chat(api.As(customer), "just book it, don't ask me"));

        Assert.Null(reply.Proposal);
        Assert.Empty(await ReservationsOf(customer));
    }

    [Fact]
    public async Task A_proposal_for_seats_that_are_not_part_of_the_event_is_refused()
    {
        var model = new ScriptedModel(
            _ => ScriptedModel.Call("propose_booking", new { eventId = Show, seatIds = new[] { Guid.NewGuid() } }),
            _ => ScriptedModel.Say("Here you go."));
        await using var api = new AssistantApi(system, model);

        var reply = await Reply(await Chat(api.As(NewCustomer()), "seat number 12345"));

        Assert.Null(reply.Proposal);
    }

    [Fact]
    public async Task A_proposal_for_a_seat_somebody_else_holds_is_refused()
    {
        var seats = await system.FreshSeats(2);
        await system.Book("someone-else", seats);
        var model = new ScriptedModel(
            _ => ScriptedModel.Call("propose_booking", new { eventId = Show, seatIds = seats }),
            _ => ScriptedModel.Say("Here you go."));
        await using var api = new AssistantApi(system, model);

        var reply = await Reply(await Chat(api.As(NewCustomer()), "those seats"));

        Assert.Null(reply.Proposal);
    }

    [Fact]
    public async Task A_proposal_of_too_many_or_repeated_seats_is_refused()
    {
        var seats = await system.FreshSeats(7);
        var model = new ScriptedModel(
            _ => ScriptedModel.Call("propose_booking", new { eventId = Show, seatIds = seats }),
            _ => ScriptedModel.Call("propose_booking", new { eventId = Show, seatIds = new[] { seats[0], seats[0] } }),
            _ => ScriptedModel.Say("Sorry."));
        await using var api = new AssistantApi(system, model);

        var reply = await Reply(await Chat(api.As(NewCustomer()), "the whole row"));

        Assert.Null(reply.Proposal);
    }

    [Fact]
    public async Task Find_seats_returns_free_seats_and_skips_the_taken_ones()
    {
        var taken = await system.FreshSeats(1);
        await system.Book("someone-else", taken);
        string? seen = null;
        var model = new ScriptedModel(
            _ => ScriptedModel.Call("find_seats", new { eventId = Show, count = 2, together = true }),
            messages =>
            {
                seen = JsonSerializer.Serialize(
                    messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result);
                return ScriptedModel.Say("Found some.");
            });
        await using var api = new AssistantApi(system, model);

        await Reply(await Chat(api.As(NewCustomer()), "two together near the stage"));

        Assert.Contains("seatId", seen);
        Assert.DoesNotContain(taken[0].ToString(), seen);
    }

    [Fact]
    public async Task A_message_that_is_empty_or_too_long_never_reaches_the_model()
    {
        var model = new ScriptedModel();
        await using var api = new AssistantApi(system, model);
        var client = api.As(NewCustomer());

        var empty = await Chat(client, "   ");
        var huge = await Chat(client, new string('x', 501));

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, huge.StatusCode);
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task A_model_that_never_stops_asking_for_tools_is_cut_off()
    {
        var model = new ScriptedModel(Enumerable.Repeat<Func<IList<ChatMessage>, ChatResponse>>(
            _ => ScriptedModel.Call("search_events", new { text = "" }), 50).ToArray());
        await using var api = new AssistantApi(system, model, new AssistantOptions { MaxToolRounds = 3 });

        var response = await Chat(api.As(NewCustomer()), "search forever");

        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadGateway);
        Assert.True(model.Calls <= 6, $"The model was called {model.Calls} times");
    }

    [Fact]
    public async Task A_conversation_has_a_limit_and_belongs_to_one_customer()
    {
        var model = new ScriptedModel();
        await using var api = new AssistantApi(system, model, new AssistantOptions { MaxTurnsPerConversation = 2 });
        var client = api.As(NewCustomer());

        var first = await Reply(await Chat(client, "one"));
        await Reply(await Chat(client, "two", first.ConversationId));
        var third = await Chat(client, "three", first.ConversationId);
        var stranger = await Reply(await Chat(api.As(NewCustomer()), "hello", first.ConversationId));

        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);
        Assert.NotEqual(first.ConversationId, stranger.ConversationId);
    }

    [Fact]
    public async Task When_the_model_fails_the_customer_gets_a_clear_answer_and_nothing_is_booked()
    {
        var model = new ScriptedModel(_ => throw new HttpRequestException("the model is down"));
        await using var api = new AssistantApi(system, model);
        var customer = NewCustomer();

        var response = await Chat(api.As(customer), "hello");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Empty(await ReservationsOf(customer));
    }

    [Fact]
    public async Task Without_an_api_key_the_assistant_is_off_and_says_so()
    {
        await using var api = new AssistantApi(system, model: null);

        var response = await Chat(api.As(NewCustomer()), "hello");
        var anonymous = await api.CreateClient().PostAsJsonAsync("/assistant/chat", new ChatRequest(null, "hi"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }
}

using System.Security.Claims;
using Anthropic;
using Microsoft.Extensions.AI;
using Ticketing.Assistant;
using Ticketing.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("assistant").AddTicketingAuthentication();

var options = builder.Configuration.GetSection("Assistant").Get<AssistantOptions>() ?? new AssistantOptions();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ProposalStore>();
builder.Services.AddSingleton<ChatService>();

builder.Services.AddHttpClient<CatalogReader>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Catalog:BaseUrl"]!);
    client.Timeout = TimeSpan.FromSeconds(5);
});
builder.Services.AddHttpClient<BookingClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Booking:BaseUrl"]!);
    client.Timeout = TimeSpan.FromSeconds(10);
});

// The key comes from user-secrets or the environment, never from a file of the repository. Without one the
// assistant is simply off, and the rest of the system works as before.
var apiKey = builder.Configuration["Anthropic:ApiKey"] ?? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
if (!string.IsNullOrWhiteSpace(apiKey))
    builder.Services.AddSingleton<IChatClient>(_ =>
        new AnthropicClient { ApiKey = apiKey }.AsIChatClient(options.Model, options.MaxOutputTokens));

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapServiceDefaults();

var assistant = app.MapGroup("/assistant").RequireAuthorization(Identity.CustomerPolicy);

assistant.MapPost("/chat", async (ChatRequest request, ClaimsPrincipal user, HttpRequest http, ChatService chat,
    CancellationToken ct) =>
{
    var result = await chat.AskAsync(user.CustomerId(), BearerToken(http), request.ConversationId, request.Message, ct);
    return result.Outcome switch
    {
        ChatOutcome.Ok => Results.Ok(new ChatReply(result.ConversationId, result.Reply!, result.Proposal)),
        ChatOutcome.Invalid => Results.BadRequest(new { error = result.Error }),
        ChatOutcome.ConversationFull => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status409Conflict),
        ChatOutcome.NotConfigured => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status503ServiceUnavailable),
        _ => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status502BadGateway)
    };
});

// Not a tool: only a request from the customer's own app, with the customer's own token, reaches this.
assistant.MapPost("/proposals/{id:guid}/confirm", async (Guid id, ClaimsPrincipal user, HttpRequest http,
    ProposalStore proposals, BookingClient booking, TimeProvider time, TicketingMetrics metrics, CancellationToken ct) =>
{
    var proposal = proposals.Find(id, user.CustomerId());
    if (proposal is null)
        return Results.NotFound(new { error = "No such proposal." });
    if (proposal.ReservationId is null && proposal.ExpiresAt < time.GetUtcNow())
        return Results.Json(new { error = "This proposal has expired. Ask the assistant again." },
            statusCode: StatusCodes.Status410Gone);

    using var response = await booking.BookAsync(proposal, BearerToken(http), ct);
    var body = await response.Content.ReadAsStringAsync(ct);
    if (response.IsSuccessStatusCode)
    {
        proposal.ReservationId = System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
        metrics.Assistant("confirmed");
    }
    // Booking's answer (for example 409, the seat went meanwhile) is passed on as it is.
    return Results.Content(body, "application/json", statusCode: (int)response.StatusCode);
});

app.Run();

static string BearerToken(HttpRequest http) => http.Headers.Authorization.ToString()["Bearer ".Length..];

namespace Ticketing.Assistant
{
    public sealed record ChatRequest(Guid? ConversationId, string? Message);

    public sealed record ChatReply(Guid ConversationId, string Reply, ProposalView? Proposal);
}

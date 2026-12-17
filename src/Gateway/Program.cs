using System.Text.RegularExpressions;
using Ticketing.Gateway;
using Ticketing.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("gateway").AddTicketingAuthentication();
builder.Services.AddRateLimits();
builder.Services.AddWaitingRoom(builder.Configuration);
// Which path goes to which service, and what is required on the way, is configuration: see appsettings.json.
builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

var app = builder.Build();

app.UseAuthentication();
app.UseRateLimiter(); // after authentication, so it knows who is asking
app.UseAuthorization();

app.MapServiceDefaults();
app.MapWaitingRoom();

// DEVELOPMENT ONLY: hands a token to anyone for any name, in place of a real sign-in.
if (app.Environment.IsDevelopment())
{
    app.MapPost("/auth/token", (TokenRequest request, IConfiguration configuration) =>
            request.CustomerId is { } id && CustomerNames.IsValid(id)
                ? Results.Ok(new TokenResponse(Identity.CreateToken(configuration, id, TimeSpan.FromHours(1))))
                : Results.BadRequest("customerId: 1 to 50 of a-z, 0-9, dot, dash, underscore"))
        .RequireRateLimiting(RateLimits.PerCaller);
}

app.MapReverseProxy();

app.Run();

namespace Ticketing.Gateway
{
    public sealed record TokenRequest(string? CustomerId);

    public sealed record TokenResponse(string Token);

    public static partial class CustomerNames
    {
        [GeneratedRegex("^[a-z0-9._-]{1,50}\\z")]
        private static partial Regex Pattern();

        public static bool IsValid(string name) => Pattern().IsMatch(name);
    }

    /// <summary>Lets tests start this application.</summary>
    public sealed class GatewayApp;
}

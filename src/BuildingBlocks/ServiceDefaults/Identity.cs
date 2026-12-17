using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Ticketing.ServiceDefaults;

/// <summary>
/// Development stand-in for a real identity provider: one shared secret both signs and checks tokens,
/// so anyone holding it can be anyone. A real provider signs with a private key that services never see.
/// </summary>
public static class Identity
{
    public const string Issuer = "ticketing-dev";
    public const string Audience = "ticketing";
    public const int MaxCustomerIdLength = 100;

    private static SymmetricSecurityKey Key(IConfiguration configuration) =>
        new(Encoding.UTF8.GetBytes(configuration["Jwt:DevSigningKey"]
            ?? throw new InvalidOperationException("Jwt:DevSigningKey is not configured")));

    public static WebApplicationBuilder AddTicketingAuthentication(this WebApplicationBuilder builder)
    {
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        // Read when first needed, so tests and hosting can still change the configuration.
        builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IConfiguration>((options, configuration) =>
            {
                options.MapInboundClaims = false; // keep "sub" as "sub"
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = Issuer,
                    ValidAudience = Audience,
                    IssuerSigningKey = Key(configuration),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ClockSkew = TimeSpan.FromSeconds(30)
                };
                // A browser cannot add a header to a WebSocket, so a live connection sends its token in the address.
                // Only for /hubs: anywhere else a token in an address would end up in logs.
                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        if (context.Request.Path.StartsWithSegments("/hubs")
                            && context.Request.Query["access_token"] is { Count: > 0 } token)
                            context.Token = token;
                        return Task.CompletedTask;
                    }
                };
            });
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(CustomerPolicy, policy => policy.RequireAuthenticatedUser()
                .RequireAssertion(context => context.User.FindFirst("sub")?.Value is
                    { Length: > 0 and <= MaxCustomerIdLength }));
        return builder;
    }

    public const string CustomerPolicy = "customer";

    /// <summary>Who is asking, taken from the checked token and never from anything else the client sends.</summary>
    public static string CustomerId(this ClaimsPrincipal user) => user.FindFirst("sub")!.Value;

    public static string CreateToken(IConfiguration configuration, string customerId, TimeSpan lifetime) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            Subject = new ClaimsIdentity([new Claim("sub", customerId)]),
            Expires = DateTime.UtcNow.Add(lifetime),
            SigningCredentials = new SigningCredentials(Key(configuration), SecurityAlgorithms.HmacSha256)
        });
}

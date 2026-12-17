using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Ticketing.ServiceDefaults;

/// <summary>
/// The pass the waiting room hands out. It names one customer and one event and expires quickly, so it cannot be
/// passed on to someone else, used for another event, or kept for later. The waiting room signs it and Booking checks it.
/// </summary>
public static class Admission
{
    public const string Header = "X-Admission";
    public const string Audience = "ticketing-admission";
    public const string RequiredCode = "waiting_room.required";

    /// <summary>The events that need a pass: the ones expected to sell out in minutes.</summary>
    public static IReadOnlySet<Guid> ProtectedEvents(IConfiguration configuration) =>
        (configuration.GetSection("WaitingRoom:ProtectedEvents").Get<Guid[]>() ?? []).ToHashSet();

    private static SymmetricSecurityKey Key(IConfiguration configuration) =>
        // A different key from the sign-in one, so a sign-in token can never pass as an admission pass.
        new(System.Text.Encoding.UTF8.GetBytes(
            (configuration["Jwt:DevSigningKey"] ?? throw new InvalidOperationException("Jwt:DevSigningKey is not configured"))
            + ":admission"));

    public static string Create(IConfiguration configuration, string customerId, Guid eventId, TimeSpan lifetime) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Identity.Issuer,
            Audience = Audience,
            Subject = new ClaimsIdentity([new Claim("sub", customerId), new Claim("event", eventId.ToString())]),
            Expires = DateTime.UtcNow.Add(lifetime),
            SigningCredentials = new SigningCredentials(Key(configuration), SecurityAlgorithms.HmacSha256)
        });

    /// <summary>True when the pass is genuine, not expired, and made for exactly this customer and this event.</summary>
    public static async Task<bool> IsValidAsync(IConfiguration configuration, string? pass, string customerId, Guid eventId)
    {
        if (string.IsNullOrWhiteSpace(pass))
            return false;
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(pass, new TokenValidationParameters
        {
            ValidIssuer = Identity.Issuer,
            ValidAudience = Audience,
            IssuerSigningKey = Key(configuration),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(5)
        });
        return result.IsValid
            && result.ClaimsIdentity.FindFirst("sub")?.Value == customerId
            && result.ClaimsIdentity.FindFirst("event")?.Value == eventId.ToString();
    }
}

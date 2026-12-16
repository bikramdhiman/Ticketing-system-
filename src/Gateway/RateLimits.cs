using System.Globalization;
using System.Threading.RateLimiting;

namespace Ticketing.Gateway;

/// <summary>
/// How often one caller may ask. A signed-in caller is counted by name, anyone else by network address.
/// The counts live in this process: two gateways would each allow the full amount.
/// </summary>
public static class RateLimits
{
    /// <summary>For browsing and everything else. (YARP keeps the name "default" for itself.)</summary>
    public const string PerCaller = "per-caller";

    /// <summary>Much tighter, for making bookings: nobody books many times in a few seconds by hand.</summary>
    public const string PerBuyer = "per-buyer";

    /// <summary>Every chat message is a paid call to a language model, so it is limited tighter than browsing.</summary>
    public const string PerAssistant = "per-assistant";

    public static IServiceCollection AddRateLimits(this IServiceCollection services) =>
        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.OnRejected = (context, _) =>
            {
                // The sliding window does not say when to come back, so name the whole window: never too early.
                var configuration = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
                context.HttpContext.Response.Headers.RetryAfter =
                    WindowSeconds(configuration).ToString(CultureInfo.InvariantCulture);
                return ValueTask.CompletedTask;
            };
            limiter.AddPolicy(PerCaller, context => Window(context, "RateLimits:PerCaller", 100));
            limiter.AddPolicy(PerBuyer, context => Window(context, "RateLimits:PerBuyer", 5));
            limiter.AddPolicy(PerAssistant, context => Window(context, "RateLimits:PerAssistant", 10));
        });

    private static int WindowSeconds(IConfiguration configuration) =>
        configuration.GetValue("RateLimits:WindowSeconds", 10);

    private static RateLimitPartition<string> Window(HttpContext context, string setting, int fallback)
    {
        var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
        var caller = context.User.FindFirst("sub")?.Value is { } name
            ? $"user:{name}"
            : $"address:{context.Connection.RemoteIpAddress}";

        // Sliding: the window moves in steps, so a burst at a boundary cannot get twice the allowance.
        return RateLimitPartition.GetSlidingWindowLimiter(caller, _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = configuration.GetValue(setting, fallback),
            Window = TimeSpan.FromSeconds(WindowSeconds(configuration)),
            SegmentsPerWindow = 5,
            QueueLimit = 0
        });
    }
}

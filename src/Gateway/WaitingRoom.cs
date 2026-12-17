using StackExchange.Redis;
using Ticketing.ServiceDefaults;

namespace Ticketing.Gateway;

public sealed record WaitingRoomOptions
{
    /// <summary>How many people are let in each time the door opens.</summary>
    public int AdmitPerInterval { get; init; } = 5;

    public TimeSpan AdmitInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a pass is good for after it is handed out.</summary>
    public TimeSpan AdmissionLifetime { get; init; } = TimeSpan.FromMinutes(10);

    public string KeyPrefix { get; init; } = "waiting-room";
}

/// <summary>Where someone stands. "open" means the event has no queue.</summary>
public sealed record QueueStatus(string State, long? Position, long? EstimatedSeconds, string? Pass)
{
    public static readonly QueueStatus Open = new("open", null, null, null);
    public static readonly QueueStatus NotQueued = new("not-queued", null, null, null);
}

/// <summary>
/// A first-come, first-served line in Redis. The line is a sorted set whose score is a ticket number from a counter,
/// so the order is exact even when two people arrive in the same millisecond. A person is in the set once, whatever
/// they do, so reloading the page cannot cost them their place or win them a second one.
/// </summary>
public sealed class WaitingRoom(IConnectionMultiplexer redis, IConfiguration configuration, WaitingRoomOptions options)
{
    // Takes the next people off the line and writes their admission in one step, so nobody is lost between the two.
    private const string Admit = """
        local ids = redis.call('ZPOPMIN', KEYS[1], ARGV[1])
        for i = 1, #ids, 2 do
          redis.call('SET', ARGV[3] .. ids[i], '1', 'PX', ARGV[2])
        end
        return #ids / 2
        """;

    private string Line(Guid eventId) => $"{options.KeyPrefix}:line:{eventId}";
    private string Counter(Guid eventId) => $"{options.KeyPrefix}:count:{eventId}";
    private string AdmittedPrefix(Guid eventId) => $"{options.KeyPrefix}:admitted:{eventId}:";

    public bool IsProtected(Guid eventId) => Admission.ProtectedEvents(configuration).Contains(eventId);

    public async Task<QueueStatus> JoinAsync(Guid eventId, string customerId)
    {
        if (!IsProtected(eventId))
            return QueueStatus.Open;
        var db = redis.GetDatabase();
        if (!await db.KeyExistsAsync(AdmittedPrefix(eventId) + customerId))
        {
            // Only if absent: joining twice keeps the first place.
            var ticket = await db.StringIncrementAsync(Counter(eventId));
            await db.SortedSetAddAsync(Line(eventId), customerId, ticket, When.NotExists);
        }
        return await StatusAsync(eventId, customerId);
    }

    public async Task<QueueStatus> StatusAsync(Guid eventId, string customerId)
    {
        if (!IsProtected(eventId))
            return QueueStatus.Open;
        var db = redis.GetDatabase();

        var remaining = await db.KeyTimeToLiveAsync(AdmittedPrefix(eventId) + customerId);
        if (remaining is { } left && left > TimeSpan.Zero)
            // A pass that runs out when the admission does, so asking again never extends it.
            return new QueueStatus("admitted", null, null, Admission.Create(configuration, customerId, eventId, left));

        var rank = await db.SortedSetRankAsync(Line(eventId), customerId);
        if (rank is null)
            return QueueStatus.NotQueued;
        var position = rank.Value + 1;
        var rounds = (position + options.AdmitPerInterval - 1) / options.AdmitPerInterval;
        return new QueueStatus("waiting", position, (long)(rounds * options.AdmitInterval.TotalSeconds), null);
    }

    public Task LeaveAsync(Guid eventId, string customerId) =>
        redis.GetDatabase().SortedSetRemoveAsync(Line(eventId), customerId);

    /// <summary>Lets the next people in. Called on a timer, once per protected event.</summary>
    public async Task<long> AdmitNextAsync(Guid eventId) =>
        (long)await redis.GetDatabase().ScriptEvaluateAsync(Admit,
            [(RedisKey)Line(eventId)],
            [options.AdmitPerInterval, (long)options.AdmissionLifetime.TotalMilliseconds, AdmittedPrefix(eventId)]);
}

/// <summary>Opens the door every few seconds. The pace is what protects the system behind it.</summary>
public sealed class WaitingRoomAdmitter(
    WaitingRoom room, IConfiguration configuration, WaitingRoomOptions options, ILogger<WaitingRoomAdmitter> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.AdmitInterval);
        do
        {
            foreach (var eventId in Admission.ProtectedEvents(configuration))
            {
                try
                {
                    var admitted = await room.AdmitNextAsync(eventId);
                    if (admitted > 0)
                        log.LogInformation("Admitted {Count} people to {EventId}", admitted, eventId);
                }
                catch (RedisException exception)
                {
                    log.LogWarning(exception, "Could not admit people to {EventId}; will try again", eventId);
                }
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }
}

public static class WaitingRoomEndpoints
{
    public static IServiceCollection AddWaitingRoom(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var options = ConfigurationOptions.Parse(configuration.GetConnectionString("Redis") ?? "127.0.0.1:6379");
            options.AbortOnConnectFail = false; // the gateway must start, and keep serving everything else, without Redis
            options.BacklogPolicy = BacklogPolicy.FailFast;
            return ConnectionMultiplexer.Connect(options);
        });
        services.AddSingleton(configuration.GetSection("WaitingRoom").Get<WaitingRoomOptions>() ?? new WaitingRoomOptions());
        services.AddSingleton<WaitingRoom>();
        services.AddHostedService<WaitingRoomAdmitter>();
        return services;
    }

    public static void MapWaitingRoom(this IEndpointRouteBuilder app)
    {
        var queue = app.MapGroup("/queue").RequireAuthorization(Identity.CustomerPolicy)
            .RequireRateLimiting(RateLimits.PerCaller);

        queue.MapPost("/{eventId:guid}", (Guid eventId, HttpContext http, WaitingRoom room) =>
            Run(() => room.JoinAsync(eventId, http.User.CustomerId())));
        queue.MapGet("/{eventId:guid}", (Guid eventId, HttpContext http, WaitingRoom room) =>
            Run(() => room.StatusAsync(eventId, http.User.CustomerId())));
        queue.MapDelete("/{eventId:guid}", async (Guid eventId, HttpContext http, WaitingRoom room) =>
        {
            await room.LeaveAsync(eventId, http.User.CustomerId());
            return Results.NoContent();
        });
    }

    private static async Task<IResult> Run(Func<Task<QueueStatus>> action)
    {
        try
        {
            return Results.Ok(await action());
        }
        catch (RedisException)
        {
            // Without Redis nobody can be placed fairly, so say so instead of guessing.
            return Results.Json(new { error = "The waiting room is not available right now. Try again in a moment." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}

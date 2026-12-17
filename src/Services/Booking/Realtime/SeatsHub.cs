using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Ticketing.ServiceDefaults;

namespace Ticketing.Booking.Realtime;

/// <summary>What happened to some seats of one event, as the browsers hear it.</summary>
public sealed record SeatsChanged(Guid EventId, IReadOnlyList<Guid> SeatIds, string State);

public static class SeatState
{
    /// <summary>Someone is paying for these seats right now.</summary>
    public const string Held = "held";

    /// <summary>The hold ended without a sale: cancelled, expired or payment failed.</summary>
    public const string Released = "released";

    /// <summary>Paid and ticketed. Final.</summary>
    public const string Sold = "sold";
}

/// <summary>
/// A browser joins the group of the event it is looking at and is told when seats change.
/// The push is only a hint for the screen. The decision about who owns a seat is still made in SQL when someone books,
/// so a lost message can make a screen out of date for a moment and can never sell a seat twice.
/// </summary>
[Authorize(Policy = Identity.CustomerPolicy)]
public sealed class SeatsHub : Hub
{
    public const string Path = "/hubs/seats";
    public const string Method = "seatsChanged";

    /// <summary>A browser looks at one event at a time. A cap stops one connection from joining thousands of groups.</summary>
    public const int MaxWatched = 5;

    public static string Group(Guid eventId) => $"event:{eventId}";

    public async Task Watch(Guid eventId)
    {
        if (!Context.Items.TryGetValue("watched", out var stored))
            Context.Items["watched"] = stored = new HashSet<Guid>();
        var watched = (HashSet<Guid>)stored!;
        if (watched.Count >= MaxWatched && !watched.Contains(eventId))
            throw new HubException($"You can watch at most {MaxWatched} events at once.");
        watched.Add(eventId);
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(eventId));
    }

    public async Task Unwatch(Guid eventId)
    {
        if (Context.Items.TryGetValue("watched", out var stored))
            ((HashSet<Guid>)stored!).Remove(eventId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, Group(eventId));
    }
}

public interface ISeatNotifier
{
    /// <summary>Tells everyone watching the event. Never throws: a screen update must not break a booking.</summary>
    Task ChangedAsync(Guid eventId, IReadOnlyCollection<Guid> seatIds, string state);
}

public sealed class SignalRSeatNotifier(IHubContext<SeatsHub> hub, ILogger<SignalRSeatNotifier> log) : ISeatNotifier
{
    public async Task ChangedAsync(Guid eventId, IReadOnlyCollection<Guid> seatIds, string state)
    {
        try
        {
            await hub.Clients.Group(SeatsHub.Group(eventId))
                .SendAsync(SeatsHub.Method, new SeatsChanged(eventId, [.. seatIds], state));
        }
        catch (Exception exception)
        {
            log.LogWarning(exception, "Could not tell watchers that seats of {EventId} are {State}", eventId, state);
        }
    }
}

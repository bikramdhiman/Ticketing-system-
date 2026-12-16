using System.Collections.Concurrent;
using Ticketing.Assistant.Seats;

namespace Ticketing.Assistant;

/// <summary>What the assistant suggested. Nothing is held or charged until the customer confirms it.</summary>
public sealed class Proposal
{
    public required Guid Id { get; init; }
    public required string CustomerId { get; init; }
    public required Guid EventId { get; init; }
    public string? EventName { get; init; }
    public required IReadOnlyList<SeatChoice> Seats { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Set once the customer confirmed and Booking created the reservation.</summary>
    public Guid? ReservationId { get; set; }

    public long TotalMinorUnits => Seats.Sum(s => s.PriceMinorUnits);
    public string Currency => Seats[0].Currency;
}

/// <summary>
/// In memory, so a restart forgets them and two copies of the service would not see each other's. Fine for a
/// proposal that lives a few minutes; a database would be needed to run several copies.
/// </summary>
public sealed class ProposalStore(TimeProvider time)
{
    private readonly ConcurrentDictionary<Guid, Proposal> _byId = new();

    public void Add(Proposal proposal)
    {
        var now = time.GetUtcNow();
        foreach (var old in _byId.Values.Where(p => p.ReservationId is null && p.ExpiresAt < now.AddMinutes(-10)))
            _byId.TryRemove(old.Id, out _);
        _byId[proposal.Id] = proposal;
    }

    /// <summary>Someone else's proposal looks exactly like a missing one.</summary>
    public Proposal? Find(Guid id, string customerId) =>
        _byId.TryGetValue(id, out var proposal) && proposal.CustomerId == customerId ? proposal : null;
}

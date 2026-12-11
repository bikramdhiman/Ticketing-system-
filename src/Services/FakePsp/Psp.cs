using System.Collections.Concurrent;

namespace Ticketing.FakePsp;

public sealed record ChargeRequest(string Reference, long AmountMinorUnits, string Currency);

public sealed record Charge(
    string ChargeId, string Reference, long AmountMinorUnits, string Currency, string Status, string? DeclineReason);

/// <summary>How badly the provider behaves. All zero means it always works. Rates go from 0 to 1.</summary>
public sealed record PspBehaviour
{
    public int LatencyMs { get; init; }

    /// <summary>The bank says no. A final answer: asking again gives the same one.</summary>
    public double DeclineRate { get; init; }

    /// <summary>503 before anything happens: no money moved.</summary>
    public double ErrorRate { get; init; }

    /// <summary>The money is taken but the answer is lost, so the caller cannot know what happened.</summary>
    public double LostResponseRate { get; init; }

    public static bool Happens(double rate) => Random.Shared.NextDouble() < rate;
}

/// <summary>The provider's records, kept in memory: restarting the simulator forgets them.</summary>
public sealed class PspStore(PspBehaviour initial)
{
    private readonly ConcurrentDictionary<string, (ChargeRequest Request, Charge Charge)> _byKey = new();

    public PspBehaviour Behaviour { get; set; } = initial;

    public IReadOnlyList<Charge> Charges => [.. _byKey.Values.Select(entry => entry.Charge)];

    /// <summary>
    /// Charges once per idempotency key; a repeat gets the first answer back.
    /// Returns null when the key was already used for a different request.
    /// </summary>
    public (Charge Charge, bool IsNew)? ChargeOnce(string key, ChargeRequest request)
    {
        var declined = PspBehaviour.Happens(Behaviour.DeclineRate);
        var candidate = new Charge($"ch_{Guid.NewGuid():N}", request.Reference, request.AmountMinorUnits,
            request.Currency, declined ? "declined" : "succeeded", declined ? "insufficient_funds" : null);

        // Atomic: of two simultaneous calls with one key, only one candidate is stored.
        var stored = _byKey.GetOrAdd(key, (request, candidate));
        if (stored.Request != request)
            return null;
        return (stored.Charge, ReferenceEquals(stored.Charge, candidate));
    }
}

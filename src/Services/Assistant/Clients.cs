using System.Net.Http.Headers;
using System.Net.Http.Json;
using Ticketing.Assistant.Seats;
using Ticketing.ServiceDefaults;

namespace Ticketing.Assistant;

public sealed record EventSummaryDto(Guid Id, string Name, string Venue, string City, DateTimeOffset StartsAt,
    long FromPriceMinorUnits, string Currency);

public sealed record EventDetailsDto(Guid Id, string Name);

public sealed record UnavailableDto(IReadOnlyList<Guid> SeatIds);

/// <summary>Reads from EventCatalog. Public data: no sign-in needed.</summary>
public sealed class CatalogReader(HttpClient http)
{
    public async Task<IReadOnlyList<EventSummaryDto>> SearchAsync(string? text, CancellationToken ct) =>
        await http.GetFromJsonAsync<List<EventSummaryDto>>(
            $"events?pageSize=10&search={Uri.EscapeDataString(text ?? "")}", ct) ?? [];

    public async Task<SeatMapDto?> GetSeatMapAsync(Guid eventId, CancellationToken ct)
    {
        using var response = await http.GetAsync($"events/{eventId}/seats", ct);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<SeatMapDto>(ct) : null;
    }

    public async Task<string?> GetEventNameAsync(Guid eventId, CancellationToken ct)
    {
        using var response = await http.GetAsync($"events/{eventId}", ct);
        return response.IsSuccessStatusCode
            ? (await response.Content.ReadFromJsonAsync<EventDetailsDto>(ct))?.Name
            : null;
    }
}

/// <summary>Talks to Booking as the customer: with the customer's own token, so it can do no more than they can.</summary>
public sealed class BookingClient(HttpClient http)
{
    public async Task<IReadOnlySet<Guid>> UnavailableAsync(Guid eventId, string token, CancellationToken ct)
    {
        using var request = Signed(HttpMethod.Get, $"bookings/events/{eventId}/unavailable", token);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<UnavailableDto>(ct))!.SeatIds.ToHashSet();
    }

    /// <summary>Books the proposal. The key makes a repeated confirmation return the same reservation.</summary>
    public async Task<HttpResponseMessage> BookAsync(Proposal proposal, string token, string? admission, CancellationToken ct)
    {
        using var request = Signed(HttpMethod.Post, "bookings", token);
        request.Content = JsonContent.Create(new { proposal.EventId, SeatIds = proposal.Seats.Select(s => s.SeatId) });
        request.Headers.Add("Idempotency-Key", $"assistant-{proposal.Id}");
        // The pass is the customer's own, from the waiting room. The assistant only passes it along.
        if (!string.IsNullOrWhiteSpace(admission))
            request.Headers.Add(Admission.Header, admission);
        return await http.SendAsync(request, ct);
    }

    private static HttpRequestMessage Signed(HttpMethod method, string url, string token) =>
        new(method, url) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) } };
}

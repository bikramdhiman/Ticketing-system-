using System.Net;
using Ticketing.Booking.Domain;
using Ticketing.SharedKernel;

namespace Ticketing.Booking.Infrastructure;

/// <summary>Booking's own copy of the shape it needs. It does not share classes with EventCatalog.</summary>
public sealed record CatalogSeatMap(Guid EventId, List<CatalogSection> Sections);
public sealed record CatalogSection(string Section, long PriceMinorUnits, string Currency, List<CatalogSeat> Seats);
public sealed record CatalogSeat(Guid SeatId);

public sealed class CatalogClient(HttpClient http, ILogger<CatalogClient> logger)
{
    public async Task<Result<CatalogSeatMap>> GetSeatMapAsync(Guid eventId, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"events/{eventId}/seats", ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return Result.Failure<CatalogSeatMap>(ReservationErrors.EventNotFound);

            response.EnsureSuccessStatusCode();
            return Result.Success((await response.Content.ReadFromJsonAsync<CatalogSeatMap>(ct))!);
        }
        // A timeout surfaces as a cancellation that the caller did not ask for.
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogWarning(ex, "EventCatalog is unreachable");
            return Result.Failure<CatalogSeatMap>(ReservationErrors.CatalogUnavailable);
        }
    }
}

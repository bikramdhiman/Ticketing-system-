using MediatR;
using Ticketing.SharedKernel;

namespace Ticketing.EventCatalog.Features;

/// <summary>The HTTP layer only translates: request to query, result to status code.</summary>
public static class EventEndpoints
{
    public static void MapEventEndpoints(this IEndpointRouteBuilder app)
    {
        var events = app.MapGroup("/events");

        events.MapGet("/", async (ISender sender, CancellationToken ct,
                string? search, int page = 1, int pageSize = 20) =>
            Results.Ok(await sender.Send(new ListEventsQuery(search, page, pageSize), ct)));

        events.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            ToHttp(await sender.Send(new GetEventQuery(id), ct)));

        events.MapGet("/{id:guid}/seats", async (Guid id, ISender sender, CancellationToken ct) =>
            ToHttp(await sender.Send(new GetSeatMapQuery(id), ct)));
    }

    // The only failure these reads can have is "not found".
    private static IResult ToHttp<T>(Result<T> result) =>
        result.IsSuccess ? Results.Ok(result.Value) : Results.NotFound(result.Error);
}

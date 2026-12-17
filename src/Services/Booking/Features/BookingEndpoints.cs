using MediatR;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using Ticketing.Booking.Domain;
using Ticketing.ServiceDefaults;
using Ticketing.SharedKernel;

namespace Ticketing.Booking.Features;

public sealed record HoldSeatsRequest(Guid EventId, List<Guid>? SeatIds);

public sealed record UnavailableSeats(IReadOnlyList<Guid> SeatIds);

public static class BookingEndpoints
{
    public static void MapBookingEndpoints(this IEndpointRouteBuilder app)
    {
        var bookings = app.MapGroup("/bookings").RequireAuthorization(Identity.CustomerPolicy);

        bookings.MapPost("/", async (HoldSeatsRequest request,
            ClaimsPrincipal user,
            [FromHeader(Name = "Idempotency-Key")] string? key, [FromHeader(Name = Admission.Header)] string? pass,
            IConfiguration configuration, ISender sender, CancellationToken ct) =>
        {
            // A protected event cannot be booked without the pass the waiting room hands out. This is the one place
            // every way of booking passes through, the assistant included, so nobody can walk around the queue.
            if (Admission.ProtectedEvents(configuration).Contains(request.EventId)
                && !await Admission.IsValidAsync(configuration, pass, user.CustomerId(), request.EventId))
                return Results.Json(new Error(Admission.RequiredCode, "This event has a waiting room. Join the queue first."),
                    statusCode: StatusCodes.Status403Forbidden);

            var result = await sender.Send(new HoldSeatsCommand(request.EventId, user.CustomerId(), request.SeatIds ?? [],
                string.IsNullOrWhiteSpace(key) ? null : key), ct);
            return result.IsSuccess
                ? Results.Created($"/bookings/{result.Value.Id}", result.Value)
                : Problem(result.Error!);
        });

        bookings.MapGet("/events/{eventId:guid}/unavailable", async (Guid eventId, ISender sender, CancellationToken ct) =>
            Results.Ok(new UnavailableSeats(await sender.Send(new GetUnavailableSeatsQuery(eventId), ct))));

        bookings.MapGet("/{id:guid}", async (Guid id,
            ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            var result = await sender.Send(new GetReservationQuery(id, user.CustomerId()), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : Problem(result.Error!);
        });

        bookings.MapDelete("/{id:guid}", async (Guid id,
            ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            var result = await sender.Send(new CancelReservationCommand(id, user.CustomerId()), ct);
            return result.IsSuccess ? Results.NoContent() : Problem(result.Error!);
        });
    }

    private static IResult Problem(Error error)
    {
        var status =
            error == ReservationErrors.NotFound || error == ReservationErrors.EventNotFound ? 404
            : error == ReservationErrors.CatalogUnavailable || error == ReservationErrors.HoldsUnavailable ? 503
            : error == ReservationErrors.SeatUnavailable || error == ReservationErrors.NotPending
              || error == ReservationErrors.Conflict || error == ReservationErrors.InProgress ? 409
            : error == ReservationErrors.KeyReused ? 422
            : 400;
        return Results.Json(error, statusCode: status);
    }
}

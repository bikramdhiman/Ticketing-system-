using MediatR;
using Microsoft.AspNetCore.Mvc;
using Ticketing.Booking.Domain;
using Ticketing.SharedKernel;

namespace Ticketing.Booking.Features;

public sealed record HoldSeatsRequest(Guid EventId, List<Guid>? SeatIds);

public static class BookingEndpoints
{
    // TEMPORARY and not secure: anyone can claim to be anyone. Day 7 takes the customer from a JWT.
    private const string CustomerHeader = "X-Customer-Id";

    public static void MapBookingEndpoints(this IEndpointRouteBuilder app)
    {
        var bookings = app.MapGroup("/bookings").AddEndpointFilter(async (context, next) =>
        {
            var customer = context.HttpContext.Request.Headers[CustomerHeader].ToString();
            return string.IsNullOrWhiteSpace(customer) || customer.Length > 100
                ? Results.BadRequest(new Error("customer.missing", $"Send a {CustomerHeader} header"))
                : await next(context);
        });

        bookings.MapPost("/", async (HoldSeatsRequest request,
            [FromHeader(Name = CustomerHeader)] string customerId,
            [FromHeader(Name = "Idempotency-Key")] string? key, ISender sender, CancellationToken ct) =>
        {
            var result = await sender.Send(new HoldSeatsCommand(request.EventId, customerId, request.SeatIds ?? [],
                string.IsNullOrWhiteSpace(key) ? null : key), ct);
            return result.IsSuccess
                ? Results.Created($"/bookings/{result.Value.Id}", result.Value)
                : Problem(result.Error!);
        });

        bookings.MapGet("/{id:guid}", async (Guid id,
            [FromHeader(Name = CustomerHeader)] string customerId, ISender sender, CancellationToken ct) =>
        {
            var result = await sender.Send(new GetReservationQuery(id, customerId), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : Problem(result.Error!);
        });

        bookings.MapDelete("/{id:guid}", async (Guid id,
            [FromHeader(Name = CustomerHeader)] string customerId, ISender sender, CancellationToken ct) =>
        {
            var result = await sender.Send(new CancelReservationCommand(id, customerId), ct);
            return result.IsSuccess ? Results.NoContent() : Problem(result.Error!);
        });
    }

    private static IResult Problem(Error error)
    {
        var status =
            error == ReservationErrors.NotFound || error == ReservationErrors.EventNotFound ? 404
            : error == ReservationErrors.CatalogUnavailable ? 503
            : error == ReservationErrors.SeatUnavailable || error == ReservationErrors.NotPending
              || error == ReservationErrors.Conflict || error == ReservationErrors.InProgress ? 409
            : error == ReservationErrors.KeyReused ? 422
            : 400;
        return Results.Json(error, statusCode: status);
    }
}

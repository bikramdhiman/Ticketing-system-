using MediatR;
using Microsoft.EntityFrameworkCore;
using Ticketing.Booking.Data;
using Ticketing.Booking.Domain;
using Ticketing.SharedKernel;

namespace Ticketing.Booking.Features;

public sealed record GetReservationQuery(Guid ReservationId, string CustomerId) : IRequest<Result<ReservationView>>;

public sealed class GetReservationHandler(BookingDbContext db)
    : IRequestHandler<GetReservationQuery, Result<ReservationView>>
{
    public async Task<Result<ReservationView>> Handle(GetReservationQuery query, CancellationToken ct)
    {
        var reservation = await db.Reservations.AsNoTracking().SingleOrDefaultAsync(
            r => r.Id == query.ReservationId && r.CustomerId == query.CustomerId, ct);

        return reservation is null
            ? Result.Failure<ReservationView>(ReservationErrors.NotFound)
            : Result.Success(ReservationView.From(reservation));
    }
}

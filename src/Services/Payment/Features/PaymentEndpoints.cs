using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Ticketing.Payment.Data;
using Ticketing.ServiceDefaults;

namespace Ticketing.Payment.Features;

public sealed record LedgerLine(string Kind, string Account, long DebitMinorUnits, long CreditMinorUnits);

public sealed record PaymentView(
    Guid ReservationId, string Status, long AmountMinorUnits, string Currency, string? FailureReason,
    IReadOnlyList<LedgerLine> Ledger);

public static class PaymentEndpoints
{
    public static void MapPaymentEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGet("/payments/{reservationId:guid}", async (
            Guid reservationId, ClaimsPrincipal user, PaymentDbContext db, CancellationToken ct) =>
        {
            var customerId = user.CustomerId();
            var payment = await db.Payments.AsNoTracking()
                .SingleOrDefaultAsync(p => p.ReservationId == reservationId && p.CustomerId == customerId, ct);
            if (payment is null)
                return Results.NotFound();

            var ledger = await db.LedgerEntries.AsNoTracking()
                .Where(e => e.PaymentId == payment.Id).OrderBy(e => e.Id)
                .Select(e => new LedgerLine(e.Kind, e.Account, e.DebitMinorUnits, e.CreditMinorUnits))
                .ToListAsync(ct);

            return Results.Ok(new PaymentView(payment.ReservationId, payment.Status.ToString(),
                payment.AmountMinorUnits, payment.Currency, payment.FailureReason, ledger));
        }).RequireAuthorization(Identity.CustomerPolicy);
}

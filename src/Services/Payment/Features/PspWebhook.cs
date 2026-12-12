using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Ticketing.Payment.Data;
using Ticketing.Payment.Domain;
using Ticketing.Payment.Infrastructure;
using Ticketing.ServiceDefaults;

namespace Ticketing.Payment.Features;

public sealed record PspEvent(string EventId, string Type, string ChargeId, string Reference, string? DeclineReason);

public static class PspWebhook
{
    public static void MapPspWebhook(this IEndpointRouteBuilder app) =>
        app.MapPost("/webhooks/psp", async (
            HttpRequest request, IConfiguration configuration, PaymentDbContext db, IPublishEndpoint bus,
            TimeProvider clock, TicketingMetrics metrics, ILoggerFactory logs, CancellationToken ct) =>
        {
            // The signature covers the exact bytes sent, so read the body before parsing anything.
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer, ct);
            var body = buffer.ToArray();
            if (!SignedByProvider(body, request.Headers["X-Psp-Signature"].ToString(),
                    configuration["Provider:WebhookSecret"]!))
                return Results.Unauthorized();

            var notice = JsonSerializer.Deserialize<PspEvent>(body, JsonSerializerOptions.Web)!;
            if (notice.Type is not ("charge.succeeded" or "charge.declined"))
                return Results.Ok();
            if (await db.WebhookReceipts.AnyAsync(r => r.ProviderEventId == notice.EventId, ct))
                return Results.Ok();

            var reservationId = Guid.Parse(notice.Reference);
            var payment = await db.Payments.SingleOrDefaultAsync(p => p.ReservationId == reservationId, ct);
            if (payment is null)
                return Results.NotFound();

            db.WebhookReceipts.Add(new WebhookReceipt { ProviderEventId = notice.EventId, ReceivedAt = clock.GetUtcNow() });
            var settles = payment.Status == PaymentStatus.Pending;
            if (settles)
                await db.SettleAsync(payment, notice.Type == "charge.succeeded", notice.ChargeId,
                    notice.DeclineReason, bus, clock.GetUtcNow());

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Someone else settled it or stored this receipt first. The provider will send it again.
                return Results.Conflict();
            }
            if (settles)
            {
                metrics.Payment(notice.Type == "charge.succeeded" ? "succeeded" : "failed");
                logs.CreateLogger(nameof(PspWebhook)).LogInformation(
                    "Payment for {ReservationId} settled by webhook: {Status}", reservationId, payment.Status);
            }
            return Results.Ok();
        });

    private static bool SignedByProvider(byte[] body, string signature, string secret)
    {
        var expected = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
        // Constant time: how long the comparison takes must not reveal how much of a guess was right.
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature.ToUpperInvariant()));
    }
}

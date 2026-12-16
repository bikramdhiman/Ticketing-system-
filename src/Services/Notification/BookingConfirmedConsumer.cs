using MailKit.Net.Smtp;
using MailKit.Security;
using MassTransit;
using MimeKit;
using StackExchange.Redis;
using Ticketing.Contracts;
using Ticketing.ServiceDefaults;

namespace Ticketing.Notification;

/// <summary>
/// Tells the buyer. An email cannot be part of a transaction, so this keeps a note per booking in Redis:
/// "sending" while one attempt works on it, "sent" afterwards. A repeated message sends nothing, and two copies
/// arriving at the same moment cannot both send, because only one can write the first note.
/// If the process dies mid-send, the "sending" note runs out after two minutes and a retry sends the email.
/// </summary>
public sealed class BookingConfirmedConsumer(
    IConnectionMultiplexer redis, IConfiguration configuration, TicketingMetrics metrics,
    ILogger<BookingConfirmedConsumer> log) : IConsumer<BookingConfirmed>
{
    public async Task Consume(ConsumeContext<BookingConfirmed> context)
    {
        var message = context.Message;
        var ct = context.CancellationToken;
        var sent = $"{configuration["Notification:KeyPrefix"] ?? "notified"}:{message.ReservationId}";
        var memory = redis.GetDatabase();
        if (!await memory.StringSetAsync(sent, "sending", TimeSpan.FromMinutes(2), When.NotExists))
        {
            if (await memory.StringGetAsync(sent) == "sent")
                return;
            // Another copy is sending it right now. Fail so this one is tried again, when that has finished.
            throw new InvalidOperationException($"Another attempt is sending the email for {message.ReservationId}");
        }

        // There is no customer directory yet, so the address is made up from the name.
        var mail = new MimeMessage
        {
            Subject = "Your tickets are confirmed",
            Body = new TextPart("plain") { Text = $"Booking {message.ReservationId} is confirmed. Enjoy the show." }
        };
        mail.From.Add(new MailboxAddress("Ticketing", "tickets@example.test"));
        mail.To.Add(new MailboxAddress(message.CustomerId, $"{message.CustomerId}@example.test"));

        try
        {
            using var smtp = new SmtpClient();
            // The local test inbox speaks plain SMTP. A real mail server must use TLS.
            await smtp.ConnectAsync(configuration["Smtp:Host"]!, configuration.GetValue<int>("Smtp:Port"),
                SecureSocketOptions.None, ct);
            await smtp.SendAsync(mail, ct);
            await smtp.DisconnectAsync(true, ct);
        }
        catch
        {
            await memory.KeyDeleteAsync(sent); // nothing was sent, so let the retry try
            throw;
        }

        await memory.StringSetAsync(sent, "sent", TimeSpan.FromDays(7));
        metrics.Email();
        log.LogInformation("Confirmation email sent for {ReservationId}", message.ReservationId);
    }
}

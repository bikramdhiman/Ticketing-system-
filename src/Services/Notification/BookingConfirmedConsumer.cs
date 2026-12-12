using MailKit.Net.Smtp;
using MailKit.Security;
using MassTransit;
using MimeKit;
using StackExchange.Redis;
using Ticketing.Contracts;
using Ticketing.ServiceDefaults;

namespace Ticketing.Notification;

/// <summary>
/// Tells the buyer. An email cannot be part of a transaction, so this remembers what it has sent: a repeated
/// message sends nothing. A crash between sending and remembering can still send it twice.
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
        if (await memory.KeyExistsAsync(sent))
            return;

        // There is no customer directory yet, so the address is made up from the name.
        var mail = new MimeMessage
        {
            Subject = "Your tickets are confirmed",
            Body = new TextPart("plain") { Text = $"Booking {message.ReservationId} is confirmed. Enjoy the show." }
        };
        mail.From.Add(new MailboxAddress("Ticketing", "tickets@example.test"));
        mail.To.Add(new MailboxAddress(message.CustomerId, $"{message.CustomerId}@example.test"));

        using (var smtp = new SmtpClient())
        {
            // The local test inbox speaks plain SMTP. A real mail server must use TLS.
            await smtp.ConnectAsync(configuration["Smtp:Host"]!, configuration.GetValue<int>("Smtp:Port"),
                SecureSocketOptions.None, ct);
            await smtp.SendAsync(mail, ct);
            await smtp.DisconnectAsync(true, ct);
        }

        await memory.StringSetAsync(sent, "1", TimeSpan.FromDays(7));
        metrics.Email();
        log.LogInformation("Confirmation email sent for {ReservationId}", message.ReservationId);
    }
}

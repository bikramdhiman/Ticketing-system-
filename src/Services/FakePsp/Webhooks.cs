using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ticketing.FakePsp;

public sealed record WebhookEvent(
    string EventId, string Type, string ChargeId, string Reference, string? DeclineReason);

/// <summary>
/// Calls the merchant back with the result of a charge, signed with a shared secret so the merchant can tell
/// it really came from the provider. This is how an answer arrives even when the direct reply was lost.
/// </summary>
public sealed class Webhooks(IHttpClientFactory clients, IConfiguration configuration, ILogger<Webhooks> log)
{
    public const string ClientName = "webhooks";

    public void Send(Charge charge, PspBehaviour behaviour)
    {
        var url = configuration["Psp:WebhookUrl"];
        if (string.IsNullOrEmpty(url) || PspBehaviour.Happens(behaviour.DropWebhookRate))
            return;

        // Not awaited: the charge request must not wait for the merchant.
        _ = DeliverAsync(url, charge, behaviour);
    }

    private async Task DeliverAsync(string url, Charge charge, PspBehaviour behaviour)
    {
        var body = JsonSerializer.Serialize(
            new WebhookEvent($"evt_{Guid.NewGuid():N}", $"charge.{charge.Status}", charge.ChargeId,
                charge.Reference, charge.DeclineReason),
            JsonSerializerOptions.Web);
        var signature = Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(configuration["Psp:WebhookSecret"]!), Encoding.UTF8.GetBytes(body)));
        var copies = PspBehaviour.Happens(behaviour.DuplicateWebhookRate) ? 2 : 1;

        await Task.Delay(behaviour.WebhookDelayMs);
        for (var copy = 0; copy < copies; copy++)
            await PostAsync(url, body, signature);
    }

    /// <summary>Tries a few times until the merchant answers with success.</summary>
    private async Task PostAsync(string url, string body, string signature)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                request.Headers.Add("X-Psp-Signature", signature);
                using var response = await clients.CreateClient(ClientName).SendAsync(request);
                if (response.IsSuccessStatusCode)
                    return;
            }
            catch (Exception exception)
            {
                log.LogWarning(exception, "Webhook attempt {Attempt} failed", attempt);
            }
            await Task.Delay(500 * attempt);
        }
    }
}

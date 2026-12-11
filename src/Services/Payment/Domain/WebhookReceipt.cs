namespace Ticketing.Payment.Domain;

/// <summary>A provider notification already handled. The key stops the same one from being applied twice.</summary>
public sealed class WebhookReceipt
{
    public required string ProviderEventId { get; init; }
    public required DateTimeOffset ReceivedAt { get; init; }
}

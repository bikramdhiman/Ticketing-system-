namespace Ticketing.Payment.Infrastructure;

public sealed record PspCharge(string ChargeId, string Status, string? DeclineReason)
{
    public bool Succeeded => Status == "succeeded";
}

public sealed class PspClient(HttpClient http)
{
    /// <summary>
    /// Returns the provider's answer. Throws when there is none (error or timeout): the outcome is then unknown,
    /// and the only safe thing is to ask again with the same key.
    /// </summary>
    public async Task<PspCharge> ChargeAsync(
        string idempotencyKey, string reference, long amountMinorUnits, string currency, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "charges")
        {
            Content = JsonContent.Create(new { reference, amountMinorUnits, currency })
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);

        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var charge = await response.Content.ReadFromJsonAsync<PspCharge>(ct);

        // Anything that is not a clear yes or no must not be mistaken for a refusal.
        return charge is { Status: "succeeded" or "declined" }
            ? charge
            : throw new InvalidOperationException($"Unexpected answer from the provider: {charge?.Status ?? "empty"}");
    }

    /// <summary>
    /// What the provider has for this reference, or null if it never charged. Throws if it cannot answer:
    /// "no answer" must never be read as "no charge".
    /// </summary>
    public async Task<PspCharge?> FindChargeAsync(string reference, CancellationToken ct)
    {
        using var response = await http.GetAsync($"charges/by-reference/{Uri.EscapeDataString(reference)}", ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PspCharge>(ct);
    }

    public async Task RefundAsync(string idempotencyKey, string chargeId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "refunds")
        {
            Content = JsonContent.Create(new { chargeId })
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);

        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }
}

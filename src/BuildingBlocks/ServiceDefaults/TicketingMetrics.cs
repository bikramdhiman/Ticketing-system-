using System.Diagnostics.Metrics;

namespace Ticketing.ServiceDefaults;

/// <summary>
/// Business counters, beside the technical ones the libraries record. A message handled again after a failed
/// save is counted again, so read them as trends; the database holds the exact numbers.
/// </summary>
public sealed class TicketingMetrics
{
    public const string MeterName = "Ticketing";

    private readonly Counter<long> _bookings;
    private readonly Counter<long> _payments;
    private readonly Counter<long> _refunds;
    private readonly Counter<long> _emails;
    private readonly Counter<long> _assistant;
    private readonly Counter<long> _tokens;

    public TicketingMetrics(IMeterFactory factory)
    {
        var meter = factory.Create(MeterName);
        _bookings = meter.CreateCounter<long>("ticketing.bookings", description: "Booking attempts");
        _payments = meter.CreateCounter<long>("ticketing.payments", description: "Settled payments");
        _refunds = meter.CreateCounter<long>("ticketing.refunds", description: "Refunds made");
        _emails = meter.CreateCounter<long>("ticketing.emails", description: "Confirmation emails sent");
        _assistant = meter.CreateCounter<long>("ticketing.assistant", description: "What the booking assistant did");
        _tokens = meter.CreateCounter<long>("ticketing.assistant.tokens", description: "Language model tokens used");
    }

    // Tags stay a short fixed list: one time series is kept for every distinct value.
    public void Booking(string result) => _bookings.Add(1, new KeyValuePair<string, object?>("result", result));
    public void Payment(string result) => _payments.Add(1, new KeyValuePair<string, object?>("result", result));
    public void Refund() => _refunds.Add(1);
    public void Email() => _emails.Add(1);
    public void Assistant(string what) => _assistant.Add(1, new KeyValuePair<string, object?>("what", what));
    public void Tokens(string kind, long count) => _tokens.Add(count, new KeyValuePair<string, object?>("kind", kind));
}

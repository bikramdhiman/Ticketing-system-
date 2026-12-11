namespace Ticketing.Payment.Domain;

public static class Accounts
{
    /// <summary>Money the provider has collected and still owes us.</summary>
    public const string ProviderReceivable = "provider_receivable";
    public const string TicketSales = "ticket_sales";
}

/// <summary>
/// One line of a double-entry ledger. Lines are only ever added: a mistake or a refund is corrected by new lines
/// the other way round, so the history stays complete.
/// </summary>
public sealed class LedgerEntry
{
    private LedgerEntry() { } // for EF Core

    public long Id { get; private set; }
    public Guid TransactionId { get; private set; }
    public Guid PaymentId { get; private set; }
    public string Kind { get; private set; } = "";
    public string Account { get; private set; } = "";
    public long DebitMinorUnits { get; private set; }
    public long CreditMinorUnits { get; private set; }
    public string Currency { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>The only way to make entries, so debits and credits are equal by construction.</summary>
    public static IReadOnlyList<LedgerEntry> Transfer(
        PaymentOrder payment, string kind, string debit, string credit, DateTimeOffset now)
    {
        var transaction = Guid.NewGuid();
        LedgerEntry Line(string account, long debitAmount, long creditAmount) => new()
        {
            TransactionId = transaction,
            PaymentId = payment.Id,
            Kind = kind,
            Account = account,
            DebitMinorUnits = debitAmount,
            CreditMinorUnits = creditAmount,
            Currency = payment.Currency,
            CreatedAt = now
        };
        return [Line(debit, payment.AmountMinorUnits, 0), Line(credit, 0, payment.AmountMinorUnits)];
    }
}

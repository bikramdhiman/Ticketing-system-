using Ticketing.SharedKernel;

namespace Ticketing.Payment.Domain;

public enum PaymentStatus
{
    /// <summary>Recorded, and the outcome is not known. The money may or may not have been taken.</summary>
    Pending,
    Succeeded,
    Failed,
    /// <summary>Taken, then given back.</summary>
    Refunded
}

/// <summary>The money owed for one reservation. There is never more than one per reservation.</summary>
public sealed class PaymentOrder : Entity<Guid>
{
    private PaymentOrder() { } // for EF Core

    public PaymentOrder(Guid reservationId, string customerId, long amountMinorUnits, string currency, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amountMinorUnits);
        Id = Guid.NewGuid();
        ReservationId = reservationId;
        CustomerId = customerId;
        AmountMinorUnits = amountMinorUnits;
        Currency = currency;
        CreatedAt = now;
    }

    public Guid ReservationId { get; private set; }
    public string CustomerId { get; private set; } = "";
    public long AmountMinorUnits { get; private set; }
    public string Currency { get; private set; } = "";
    public PaymentStatus Status { get; private set; }
    public string? ProviderChargeId { get; private set; }
    public string? FailureReason { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    /// <summary>Returns the ledger entries that must be saved together with this change.</summary>
    public IReadOnlyList<LedgerEntry> Succeed(string providerChargeId, DateTimeOffset now)
    {
        Settle(PaymentStatus.Succeeded, providerChargeId);
        return LedgerEntry.Transfer(this, "Charge",
            debit: Accounts.ProviderReceivable, credit: Accounts.TicketSales, now);
    }

    public void Fail(string providerChargeId, string reason)
    {
        Settle(PaymentStatus.Failed, providerChargeId);
        FailureReason = reason;
    }

    /// <summary>Adds lines the other way round; the original charge stays in the ledger.</summary>
    public IReadOnlyList<LedgerEntry> Refund(DateTimeOffset now)
    {
        if (Status != PaymentStatus.Succeeded)
            throw new InvalidOperationException($"Payment {Id} is {Status}, there is nothing to refund.");
        Status = PaymentStatus.Refunded;
        return LedgerEntry.Transfer(this, "Refund",
            debit: Accounts.TicketSales, credit: Accounts.ProviderReceivable, now);
    }

    private void Settle(PaymentStatus outcome, string providerChargeId)
    {
        if (Status != PaymentStatus.Pending)
            throw new InvalidOperationException($"Payment {Id} is already {Status}.");
        Status = outcome;
        ProviderChargeId = providerChargeId;
    }
}

using Ticketing.Payment.Domain;

namespace Ticketing.UnitTests;

public sealed class PaymentTests
{
    private static PaymentOrder Order() => new(Guid.NewGuid(), "asha", 1_600_000, "INR", DateTimeOffset.UtcNow);

    [Fact]
    public void Succeeding_books_equal_debit_and_credit_under_one_transaction()
    {
        var ledger = Order().Succeed("ch_1", DateTimeOffset.UtcNow);

        Assert.Equal(2, ledger.Count);
        Assert.Equal(1_600_000, ledger.Sum(e => e.DebitMinorUnits));
        Assert.Equal(1_600_000, ledger.Sum(e => e.CreditMinorUnits));
        Assert.Single(ledger.Select(e => e.TransactionId).Distinct());
    }

    [Fact]
    public void A_settled_payment_cannot_change_its_mind()
    {
        var paid = Order();
        paid.Succeed("ch_1", DateTimeOffset.UtcNow);

        Assert.Throws<InvalidOperationException>(() => paid.Succeed("ch_1", DateTimeOffset.UtcNow));
        Assert.Throws<InvalidOperationException>(() => paid.Fail("ch_1", "late refusal"));
        Assert.Equal(PaymentStatus.Succeeded, paid.Status);
    }
}

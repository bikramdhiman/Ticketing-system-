namespace Ticketing.SharedKernel;

/// <summary>
/// A value object: no identity, immutable, equal when its fields are equal (a record gives that for free).
/// Amounts are whole minor units (paise, cents), so no rounding error can creep into the ledger.
/// </summary>
public sealed record Money
{
    public Money(long minorUnits, string currency)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minorUnits);
        ArgumentException.ThrowIfNullOrWhiteSpace(currency);
        MinorUnits = minorUnits;
        Currency = currency.ToUpperInvariant();
    }

    public long MinorUnits { get; }
    public string Currency { get; }

    public static Money operator +(Money left, Money right) =>
        left.Currency == right.Currency
            ? new Money(checked(left.MinorUnits + right.MinorUnits), left.Currency)
            : throw new InvalidOperationException($"Cannot add {right.Currency} to {left.Currency}");
}

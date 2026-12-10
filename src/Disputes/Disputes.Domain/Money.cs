using System.Globalization;

namespace DisputePortal.Disputes.Domain;

/// <summary>
/// An amount of money in minor units (cents) with its ISO 4217 currency code.
/// </summary>
/// <remarks>
/// Amounts are whole numbers of cents, so arithmetic is exact. Floating-point types cannot represent most decimal
/// fractions (0.1 + 0.2 is not 0.3) and would introduce rounding errors into balances and credits.
/// Formatting for people happens in the user interface only.
/// </remarks>
public readonly record struct Money : IComparable<Money>
{
    public const string Rand = "ZAR";

    public Money(long minor, string currency)
    {
        if (currency is not { Length: 3 } || !currency.All(char.IsAsciiLetterUpper))
        {
            throw new ArgumentException("Currency must be a three-letter ISO 4217 code in upper case.", nameof(currency));
        }

        Minor = minor;
        Currency = currency;
    }

    /// <summary>The amount in minor units, for example 12550 for R125.50.</summary>
    public long Minor { get; }

    /// <summary>ISO 4217 currency code, for example ZAR.</summary>
    public string Currency { get; }

    public bool IsPositive => Minor > 0;

    /// <summary>Creates a South African rand amount from cents.</summary>
    public static Money Zar(long cents) => new(cents, Rand);

    public int CompareTo(Money other)
    {
        EnsureSameCurrency(other);
        return Minor.CompareTo(other.Minor);
    }

    public static bool operator <(Money left, Money right) => left.CompareTo(right) < 0;

    public static bool operator >(Money left, Money right) => left.CompareTo(right) > 0;

    public static bool operator <=(Money left, Money right) => left.CompareTo(right) <= 0;

    public static bool operator >=(Money left, Money right) => left.CompareTo(right) >= 0;

    /// <summary>Invariant text for logs and diagnostics, for example "ZAR 125.50". Not for display to clients.</summary>
    public override string ToString() =>
        $"{Currency} {(Minor / 100m).ToString("0.00", CultureInfo.InvariantCulture)}";

    private void EnsureSameCurrency(Money other)
    {
        if (!string.Equals(Currency, other.Currency, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Cannot compare {Currency} with {other.Currency}.");
        }
    }
}

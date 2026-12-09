using System.Globalization;

namespace Sunwax.SharedKernel;

/// <summary>
/// Geldbetrag mit Währung. Immer decimal, nie Fliesskomma.
/// </summary>
public readonly record struct Money(decimal Amount, string Currency)
{
    public const string Chf = "CHF";

    public static Money Zero(string currency = Chf) => new(0m, currency);
    public static Money Chf_(decimal amount) => new(amount, Chf);

    public static Money operator +(Money a, Money b)
    {
        EnsureSameCurrency(a, b);
        return a with { Amount = a.Amount + b.Amount };
    }

    public static Money operator -(Money a, Money b)
    {
        EnsureSameCurrency(a, b);
        return a with { Amount = a.Amount - b.Amount };
    }

    public static Money operator -(Money a) => a with { Amount = -a.Amount };

    /// <summary>Kaufmännische Rundung auf 2 Nachkommastellen.</summary>
    public Money Round() => this with { Amount = Math.Round(Amount, 2, MidpointRounding.AwayFromZero) };

    /// <summary>Rappenrundung auf 0.05 (Schweizer Barzahlung/Rechnung).</summary>
    public Money RoundTo5Rappen() =>
        this with { Amount = Math.Round(Amount * 20m, 0, MidpointRounding.AwayFromZero) / 20m };

    /// <summary>Schweizer Format, z. B. "CHF 1'234.50".</summary>
    public override string ToString()
    {
        var nf = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
        nf.NumberGroupSeparator = "'";
        return $"{Currency} {Amount.ToString("#,##0.00", nf)}";
    }

    private static void EnsureSameCurrency(Money a, Money b)
    {
        if (!string.Equals(a.Currency, b.Currency, StringComparison.Ordinal))
            throw new InvalidOperationException($"Währungen unterschiedlich: {a.Currency} / {b.Currency}");
    }
}

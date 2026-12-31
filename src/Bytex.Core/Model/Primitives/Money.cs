using System.Globalization;

namespace Bytex.Core.Model.Primitives;

/// <summary>
/// A monetary amount in a specific currency. Amounts may be negative.
/// </summary>
public readonly record struct Money : IComparable<Money>, IComparable
{
    public Money(decimal amount, Currency currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        Currency = currency;
        Amount = decimal.Round(amount, currency.Precision, MidpointRounding.ToEven);
    }

    public decimal Amount { get; }

    public Currency Currency { get; }

    public bool IsZero => Amount == 0m;

    public bool IsPositive => Amount > 0m;

    public bool IsNegative => Amount < 0m;

    public static Money Zero(Currency currency) => new(0m, currency);

    /// <summary>
    /// Parses text in the form "123.45 USD".
    /// </summary>
    public static Money Parse(string text) => Parse(text, preservePrecision: false);

    internal static Money Parse(string text, bool preservePrecision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        string[] parts = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            throw new FormatException($"Money text '{text}' must be in the form '<amount> <currency>'.");
        }

        string code = parts[1];
        Currency? known = Currency.Find(code.ToUpperInvariant());
        decimal amount = decimal.Parse(parts[0], Price.InputStyle(parts[0], wholeUnits: known?.Precision == 0), CultureInfo.InvariantCulture);
        Currency currency = known ?? Currency.FromCode(code);
        if (preservePrecision && amount.Scale != currency.Precision && amount.Scale <= Currency.MaxPrecision)
        {
            currency = new Currency(currency.Code, amount.Scale, currency.IsoCode, currency.Name, currency.Type);
        }
        return new Money(amount, currency);
    }

    public Money Negate() => new(-Amount, Currency);

    public Money Abs() => new(Math.Abs(Amount), Currency);

    public int CompareTo(Money other)
    {
        EnsureSameCurrency(other);
        return Amount.CompareTo(other.Amount);
    }

    public int CompareTo(object? obj) => obj is Money other ? CompareTo(other) : throw new ArgumentException("Object is not a Money.", nameof(obj));

    private void EnsureSameCurrency(Money other)
    {
        if (!Currency.Equals(other.Currency))
        {
            throw new InvalidOperationException($"Cannot combine {Currency} with {other.Currency}.");
        }
    }

    public static Money operator +(Money left, Money right)
    {
        left.EnsureSameCurrency(right);
        return new Money(left.Amount + right.Amount, FinerCurrency(left, right));
    }

    public static Money operator -(Money left, Money right)
    {
        left.EnsureSameCurrency(right);
        return new Money(left.Amount - right.Amount, FinerCurrency(left, right));
    }

    private static Currency FinerCurrency(Money left, Money right) =>
        left.Currency.Precision >= right.Currency.Precision ? left.Currency : right.Currency;

    public static Money operator -(Money value) => value.Negate();

    public static Money operator *(Money left, decimal right) => new(left.Amount * right, left.Currency);

    public static Money operator /(Money left, decimal right) => new(left.Amount / right, left.Currency);

    public static bool operator <(Money left, Money right) => left.CompareTo(right) < 0;

    public static bool operator >(Money left, Money right) => left.CompareTo(right) > 0;

    public static bool operator <=(Money left, Money right) => left.CompareTo(right) <= 0;

    public static bool operator >=(Money left, Money right) => left.CompareTo(right) >= 0;

    public string ToFormattedString() => Amount.ToString("N" + Currency.Precision.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) + " " + Currency.Code;

    public override string ToString() => Amount.ToString("F" + Currency.Precision.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) + " " + Currency.Code;
}

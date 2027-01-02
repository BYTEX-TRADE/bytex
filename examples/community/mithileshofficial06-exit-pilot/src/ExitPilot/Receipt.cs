using System.Globalization;

namespace ExitPilot;

/// <summary>What was promised for one validator, what was delivered, and how the difference came about. Money in USDT.</summary>
public sealed record Receipt(
    string Day,
    int Validator,
    long Asked,
    decimal Price,
    decimal Promised,
    long Unlock,
    long Expected,
    int MarginDays,
    long? Paid,
    long? Sold,
    decimal Sale,
    decimal SaleFee,
    decimal Gain,
    decimal Funding,
    decimal ShortFees,
    decimal Transfers,
    decimal Lost,
    string Protection)
{
    public const string Header = "day,validator,asked_utc,promised_price,promised,unlock_utc,expected_utc,margin_days,paid_utc,sold_utc,sale,sale_fee,short_gain,funding,short_fees,transfers,lost_on_failed_exchange,delivered,difference,difference_percent,without_protection,protection";

    public const string Kept = "kept";

    /// <summary>ETH sale, gain or loss of the short and funding, less all costs.</summary>
    public decimal Delivered => Sale - SaleFee + Gain + Funding - ShortFees - Transfers - Lost;

    public decimal Difference => Delivered - Promised;

    public decimal Percent => Promised == 0m ? 0m : 100m * Difference / Promised;

    /// <summary>The same ETH sold at the same moment, without a short.</summary>
    public decimal WithoutProtection => Sale - SaleFee;

    public string ToCsv() => string.Create(CultureInfo.InvariantCulture,
        $"{Day},{Validator},{Lists.Utc(Asked)},{Price:0.00},{Promised:0.00},{Lists.Utc(Unlock)},{Lists.Utc(Expected)},{MarginDays},{Time(Paid)},{Time(Sold)},{Sale:0.00},{SaleFee:0.00},{Gain:0.00},{Funding:0.00},{ShortFees:0.00},{Transfers:0.00},{Lost:0.00},{Delivered:0.00},{Difference:0.00},{Percent:0.0000},{WithoutProtection:0.00},{Protection}");

    private static string Time(long? seconds) => seconds is { } value ? Lists.Utc(value) : string.Empty;
}

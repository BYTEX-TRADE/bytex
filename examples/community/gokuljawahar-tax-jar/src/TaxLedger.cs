using System.Text.Json;

namespace TaxJar;

/// <summary>The tax rules. The defaults are India's: 30% plus 4% cess, no relief for losses, year starting 1 April.</summary>
public sealed record TaxRules
{
    public decimal Rate { get; init; } = 0.312m;

    /// <summary>False in India: a losing sale does not reduce the tax on a winning one.</summary>
    public bool LossesReduceTax { get; init; }

    public int YearStartMonth { get; init; } = 4;

    public int YearStartDay { get; init; } = 1;

    /// <summary>Local time minus UTC. India is +5:30.</summary>
    public int UtcOffsetMinutes { get; init; } = 330;

    /// <summary>The calendar year in which the tax year containing <paramref name="time"/> began.</summary>
    public int YearOf(DateTimeOffset time)
    {
        DateTimeOffset local = time.ToOffset(TimeSpan.FromMinutes(UtcOffsetMinutes));
        DateTime start = new(local.Year, YearStartMonth, YearStartDay);
        return local.DateTime >= start ? local.Year : local.Year - 1;
    }
}

/// <summary>One finished tax year.</summary>
public sealed record TaxYear(int StartYear, decimal Profit, decimal Tax);

/// <summary>
/// The jar. It fills after each winning sale, and is paid out when a new tax year begins.
/// It knows nothing about prices or orders, so its arithmetic can be checked by hand.
/// </summary>
public sealed class TaxLedger(TaxRules rules)
{
    private readonly List<TaxYear> _finished = [];
    private int? _year;

    /// <summary>Tax set aside for the current tax year.</summary>
    public decimal Jar { get; private set; }

    /// <summary>Gains minus losses since the tax year began, before tax.</summary>
    public decimal YearProfit { get; private set; }

    /// <summary>Tax for finished years. This money has left the trader for good.</summary>
    public decimal PaidOut { get; private set; }

    public decimal TotalTax => PaidOut + Jar;

    public int? Year => _year;

    public IReadOnlyList<TaxYear> FinishedYears => _finished;

    /// <summary>The tax owed is larger than everything made this year.</summary>
    public bool TaxExceedsProfit => Jar > 0m && Jar > YearProfit;

    /// <summary>Starts a new tax year if <paramref name="now"/> falls in one, paying the jar out.</summary>
    public void AdvanceTo(DateTimeOffset now)
    {
        int year = rules.YearOf(now);
        if (_year is { } current && year > current)
        {
            _finished.Add(new TaxYear(current, YearProfit, Jar));
            PaidOut += Jar;
            Jar = 0m;
            YearProfit = 0m;
        }

        if (_year is null || year > _year)
        {
            _year = year;
        }
    }

    public void RecordSale(DateTimeOffset time, decimal gain)
    {
        AdvanceTo(time);
        YearProfit += gain;
        if (rules.LossesReduceTax)
        {
            Jar = Math.Max(0m, YearProfit) * rules.Rate;
        }
        else if (gain > 0m)
        {
            Jar += gain * rules.Rate;
        }
    }

    public byte[] Save() => JsonSerializer.SerializeToUtf8Bytes(new Saved(_year, Jar, YearProfit, PaidOut, _finished));

    public void Load(byte[] bytes)
    {
        Saved saved = JsonSerializer.Deserialize<Saved>(bytes) ?? throw new InvalidOperationException("The saved tax jar is empty.");
        _year = saved.Year;
        Jar = saved.Jar;
        YearProfit = saved.YearProfit;
        PaidOut = saved.PaidOut;
        _finished.Clear();
        _finished.AddRange(saved.Finished);
    }

    private sealed record Saved(int? Year, decimal Jar, decimal YearProfit, decimal PaidOut, List<TaxYear> Finished);
}

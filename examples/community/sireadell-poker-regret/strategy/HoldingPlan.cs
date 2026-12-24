namespace Sireadell.PokerRegret;

/// <summary>
/// What should be held after each day end, as money in each coin. It knows prices, equity and past stops, and nothing
/// about orders, so it can be tested and restarted on its own.
/// </summary>
public sealed class HoldingPlan
{
    /// <summary>The look-back of <see cref="HoldingRule.Trend90"/>, in day ends.</summary>
    public const int TrendDays = 90;

    private readonly PokerRegretConfig _config;
    private readonly RegretBook _book;
    private readonly List<DayEnd> _days = [];
    private readonly bool[] _bought = new bool[DayClock.Coins];

    public HoldingPlan(PokerRegretConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _book = new RegretBook(clip: config.Rule != HoldingRule.NoClip);
        Safety = new SafetyRule(config.CoolOffDays, config.BrakeDrawdown, config.BrakeDays);
    }

    public SafetyRule Safety { get; }

    public IReadOnlyList<decimal> Shares => _book.Shares;

    /// <summary>
    /// Scores the day for the regret book. This happens every day, also when a stop or the brake keeps a coin out of the
    /// account. Null on the first day, which only stores its closes.
    /// </summary>
    public LedgerRow? Learn(DayEnd end)
    {
        ArgumentNullException.ThrowIfNull(end);
        LedgerRow? row = _days.Count == 0
            ? null
            : _book.Learn(end.Day, (end.Btc / _days[^1].Btc) - 1m, (end.Eth / _days[^1].Eth) - 1m);
        _days.Add(end);
        if (_days.Count > TrendDays + 1)
        {
            _days.RemoveAt(0);
        }

        return row;
    }

    public void StopFilled(int coin)
    {
        Safety.StopFilled(coin);
        _bought[coin] = false;
    }

    /// <summary>The money that should be in each coin. Call once after each <see cref="Learn"/>.</summary>
    public decimal[] Targets(decimal equity, IReadOnlyList<decimal> held)
    {
        ArgumentNullException.ThrowIfNull(held);
        if (Safety.EndDay(equity))
        {
            Array.Clear(_bought);
        }

        decimal[] targets = new decimal[DayClock.Coins];
        for (int i = 0; i < targets.Length; i++)
        {
            targets[i] = Safety.Braked || Safety.Blocked(i) ? 0m : Wanted(i, equity, held[i]);
        }

        return targets;
    }

    private decimal Wanted(int coin, decimal equity, decimal held)
    {
        decimal half = _config.MaxInvested / 2m * equity;
        switch (_config.Rule)
        {
            case HoldingRule.ConstantMix:
                return (coin == 0 ? _config.MixBtc : _config.MixEth) * equity;
            case HoldingRule.Trend90:
                return _days.Count > TrendDays && Close(_days[^1], coin) > Close(_days[^(TrendDays + 1)], coin) ? half : 0m;
            case HoldingRule.BuyAndHold:
                // Bought once. A purchase the venue filled only in part is topped up until it is inside the band.
                _bought[coin] |= held > 0m && Math.Abs(half - held) < _config.RebalanceBand * equity;
                return _bought[coin] ? held : half;
            default:
                return _config.MaxInvested * _book.Shares[coin + 1] * equity;
        }
    }

    private static decimal Close(DayEnd end, int coin) => coin == 0 ? end.Btc : end.Eth;

    public string Save() => string.Join(';',
        _book.Save(), Safety.Save(), _bought[0] ? "1" : "0", _bought[1] ? "1" : "0",
        string.Join('|', _days.Select(d => string.Join(',', Text.Of(d.Day), Text.Of(d.Btc), Text.Of(d.Eth), d.Complete ? "1" : "0"))));

    public void Load(string state)
    {
        ArgumentNullException.ThrowIfNull(state);
        string[] f = state.Split(';');
        _book.Load(f[0]);
        Safety.Load(f[1]);
        _bought[0] = f[2] == "1";
        _bought[1] = f[3] == "1";
        _days.Clear();
        foreach (string day in f[4].Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] d = day.Split(',');
            _days.Add(new DayEnd(Text.Long(d[0]), Text.Decimal(d[1]), Text.Decimal(d[2]), d[3] == "1"));
        }
    }
}

using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace RebalancePremium;

/// <summary>
/// A long-only spot basket that decides once a day at 00:00 UTC. Sells go out first; what they raise pays for the buys
/// one candle later, so the account never needs credit.
/// </summary>
public sealed class RebalancePremiumStrategy : Strategy<RebalancePremiumConfig>
{
    private static readonly SamplingRule Candles = new(4, SamplingMethod.Hour, PriceType.Last);

    /// <summary>Below this the venue would refuse the order.</summary>
    private const decimal MinNotional = 10m;

    private readonly SortedDictionary<string, Coin> _coins = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, decimal> _pendingBuys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private readonly DrawdownBrake _brake;
    private readonly Venue _venue;
    private readonly Currency _quote;
    private UniversePeriod? _universe;

    public RebalancePremiumStrategy(RebalancePremiumConfig config)
        : base(config)
    {
        _venue = new Venue(config.Venue);
        _quote = Currency.FromCode(config.QuoteCurrency);
        _brake = new DrawdownBrake(config.BrakeDrawdown);
    }

    protected override void OnStart()
    {
        foreach (string symbol in Config.Universe.SelectMany(p => p.Members).Append(Config.TrendCoin).Distinct(StringComparer.Ordinal))
        {
            MarketKey key = new(new Symbol(symbol), _venue);
            Instrument instrument = Cache.Instrument(key)
                ?? throw new InvalidOperationException($"{key} is not in the catalog. Run the prepare command first.");
            _coins.Add(symbol, new Coin(instrument));
            CandleSeries series = new(key, Candles);
            RequestBars(series);
            SubscribeBars(series);
        }

        // One nanosecond after the candle boundary: timers run before data of the same instant, and a decision needs
        // the last candle of every coin.
        UnixNanos first = Clock.Timestamp.CeilTo(Candles.IntervalNanos).AddNanos(1);
        SetTimer("candle", Candles.Interval, first, callback: _ => OnCandlesClosed(), fireImmediately: true);
    }

    protected override void OnBar(Bar bar) => Observe(bar);

    protected override void OnHistoricalData(IData data)
    {
        if (data is Bar bar)
        {
            Observe(bar);
        }
    }

    protected override void OnOrderDenied(OrderDenied e) => Log.LogWarning("{Order} denied: {Reason}", e.ClientOrderId, e.Reason);

    private void Observe(Bar bar) => _coins[bar.CandleSeries.MarketKey.Symbol.Value].Observe(bar);

    private void OnCandlesClosed()
    {
        UnixNanos boundary = Clock.Timestamp.FloorTo(Candles.IntervalNanos);
        if (boundary.Value % UnixNanos.NanosPerDay == 0)
        {
            Decide((int)(boundary.Value / UnixNanos.NanosPerDay));
        }
        else if (_pendingBuys.Count > 0)
        {
            Buy((int)(boundary.Value / UnixNanos.NanosPerDay));
        }
    }

    // ----- The daily decision -----

    private void Decide(int day)
    {
        // An order for a halted coin waits for a candle that may never come. It is taken back before a new decision.
        CancelAllOrdersAllInstruments();
        _pendingBuys.Clear();

        decimal equity = Investable(day);
        bool selected = SelectUniverse(day);
        if (Config.Layer >= BasketLayer.CollapseGuard)
        {
            FlagCollapses(day);
        }

        if (Config.Layer >= BasketLayer.DrawdownBrake)
        {
            _brake.Update(Equity(), TrendIsDown(day));
        }

        Dictionary<string, decimal> targets = Targets(day);
        bool rebalance = selected || (Config.Layer > BasketLayer.Drift && _coins.Any(c => LeftItsBand(c.Key, c.Value, targets, equity, day)));
        foreach ((string symbol, Coin coin) in _coins)
        {
            decimal held = Holding(coin);
            decimal target = targets.GetValueOrDefault(symbol);
            bool leaving = target == 0m && held * coin.Close >= MinNotional && (rebalance || HasEnded(symbol, day));
            decimal excess = held * coin.Close - target * equity;
            if (!coin.IsTrading(day) || !(leaving || (rebalance && Math.Abs(excess) >= Config.MinTrade * equity)))
            {
                continue;
            }

            if (excess > 0m)
            {
                Quantity quantity = leaving ? coin.Instrument.MakeQuantity(held) : coin.Instrument.MakeQuantity(Math.Min(held, excess / coin.Close));
                Submit(coin, OrderSide.Sell, quantity, selected ? "selection" : _collapsed.Contains(symbol) ? "collapse" : "rebalance");
            }
            else
            {
                _pendingBuys[symbol] = target;
            }
        }
    }

    /// <summary>Spends no more than the cash that is there; when it is short, every buy shrinks by the same factor.</summary>
    private void Buy(int day)
    {
        decimal equity = Investable(day);
        List<(Coin Coin, decimal Amount)> wanted = [];
        foreach ((string symbol, decimal target) in _pendingBuys)
        {
            Coin coin = _coins[symbol];
            decimal amount = target * equity - Holding(coin) * coin.Close;

            // The gap was wide enough at the decision; one candle later it may have closed a little, but not by half.
            if (amount >= Math.Max(MinNotional, Config.MinTrade * equity / 2m))
            {
                wanted.Add((coin, amount));
            }
        }

        _pendingBuys.Clear();
        decimal total = wanted.Sum(w => w.Amount);
        decimal spendable = (Account().BalanceFree(_quote)?.Amount ?? 0m) * (1m - Config.CashBuffer);
        decimal scale = total > spendable ? spendable / total : 1m;
        foreach ((Coin coin, decimal amount) in wanted)
        {
            Submit(coin, OrderSide.Buy, coin.Instrument.MakeQuantity(amount * scale / coin.Close), "rebalance");
        }
    }

    private void Submit(Coin coin, OrderSide side, Quantity quantity, string reason)
    {
        if (quantity.Value * coin.Close < MinNotional)
        {
            return;
        }

        bool sell = side == OrderSide.Sell;
        IReadOnlyList<string> tags = [$"exit:{reason}"];
        SubmitOrder(Config.Execution == BasketExecution.Market
            ? OrderFactory.Market(coin.Instrument.Id, side, quantity, reduceOnly: sell, tags: tags)
            : OrderFactory.MarketToLimit(coin.Instrument.Id, side, quantity, TimeInForce.AtTheOpen, reduceOnly: sell, tags: tags));
    }

    // ----- Universe, guard and trend -----

    private bool SelectUniverse(int day)
    {
        DateOnly today = DateOf(day);
        UniversePeriod? current = Config.Universe.Where(p => p.From <= today).MaxBy(p => p.From);
        if (current == _universe)
        {
            return false;
        }

        _universe = current;
        _collapsed.Clear();
        Log.LogInformation("{Date}: basket {Members}", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), string.Join(' ', Members()));
        return true;
    }

    /// <summary>
    /// Rebalancing buys what fell. That is the point until a coin is on its way to zero, when every purchase is lost, so
    /// a coin that halves against the median member within a week is sold and stays out until the next selection.
    /// </summary>
    private void FlagCollapses(int day)
    {
        List<(string Symbol, decimal Growth)> growth = [];
        foreach (string symbol in Members())
        {
            if (_coins[symbol].Closes(day, Config.GuardDays) is { } closes)
            {
                growth.Add((symbol, closes[^1] / closes[0]));
            }
        }

        if (growth.Count == 0)
        {
            return;
        }

        decimal floor = (1m - Config.GuardDrop) * BasketMath.Median(growth.Select(g => g.Growth));
        foreach ((string symbol, _) in growth.Where(g => g.Growth < floor && _collapsed.Add(g.Symbol)))
        {
            Log.LogWarning("{Date}: {Symbol} collapsed against the basket", DateOf(day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), symbol);
        }
    }

    private bool TrendIsDown(int day)
    {
        Coin coin = _coins[Config.TrendCoin];
        return coin.Closes(day, Config.TrendDays - 1) is { } closes && closes[^1] < closes.Average();
    }

    private bool HasEnded(string symbol, int day) => Config.AnnouncedExits.TryGetValue(symbol, out DateOnly end) && DateOf(day) >= end;

    // ----- Target weights -----

    private IEnumerable<string> Members() => _universe?.Members.Take(Config.BasketSize) ?? [];

    private Dictionary<string, decimal> Targets(int day)
    {
        List<(string Symbol, double[] Returns)> open = [];
        bool needsHistory = Config.Layer >= BasketLayer.InverseVolatility;
        foreach (string symbol in Members())
        {
            Coin coin = _coins[symbol];
            decimal[]? closes = coin.Closes(day, Config.VolatilityDays);
            if (coin.IsTrading(day) && !HasEnded(symbol, day) && !_collapsed.Contains(symbol) && (closes is not null || !needsHistory))
            {
                open.Add((symbol, closes is null ? [] : BasketMath.Returns(closes)));
            }
        }

        if (open.Count == 0)
        {
            return [];
        }

        double[] weights = needsHistory
            ? BasketMath.InverseVolatilityWeights([.. open.Select(o => BasketMath.Volatility(o.Returns))], (double)Config.MaxWeight)
            : [.. open.Select(_ => 1d / open.Count)];
        double exposure = 1d;
        if (Config.Layer >= BasketLayer.VolatilityTarget)
        {
            exposure = Math.Min(1d, (double)Config.VolatilityTarget / BasketMath.BasketVolatility(weights, [.. open.Select(o => o.Returns)]));
        }

        decimal scale = (decimal)exposure * (1m - Config.CashBuffer) * (_brake.Engaged ? Config.BrakeFactor : 1m);
        return open.Zip(weights).ToDictionary(o => o.First.Symbol, o => decimal.Round((decimal)o.Second * scale, 6), StringComparer.Ordinal);
    }

    private bool LeftItsBand(string symbol, Coin coin, Dictionary<string, decimal> targets, decimal equity, int day)
    {
        if (!coin.IsTrading(day))
        {
            return false;
        }

        decimal value = Holding(coin) * coin.Close;
        decimal target = targets.GetValueOrDefault(symbol) * equity;
        return target == 0m ? value >= MinNotional : Math.Abs(value - target) >= Math.Max(Config.Band * target, Config.MinTrade * equity);
    }

    // ----- Account -----

    private Account Account() => Portfolio.Account(_venue) ?? throw new InvalidOperationException($"No account at {_venue}.");

    private decimal Holding(Coin coin) => Portfolio.NetPosition(coin.Instrument.Id);

    /// <summary>Cash plus coins. A margin account keeps the cost of its positions in the balance, a cash account does not.</summary>
    private decimal Equity()
    {
        Account account = Account();
        decimal balance = account.BalanceTotal(_quote)?.Amount ?? 0m;
        return balance + (account is CashAccount
            ? _coins.Values.Sum(c => Holding(c) * c.Close)
            : Portfolio.UnrealizedPnls(_venue).Values.Sum(m => m.Amount));
    }

    /// <summary>
    /// What the weights are fractions of. The value stuck in a halted coin is left out: the others cannot be bought with
    /// it, and counting it would leave them short of their targets for as long as the halt lasts.
    /// </summary>
    private decimal Investable(int day) => Equity() - _coins.Values.Where(c => !c.IsTrading(day)).Sum(c => Holding(c) * c.Close);

    private static DateOnly DateOf(int day) => DateOnly.FromDateTime(DateTime.UnixEpoch).AddDays(day);

    /// <summary>What the strategy remembers about one coin.</summary>
    private sealed class Coin(Instrument instrument)
    {
        private readonly Dictionary<int, decimal> _daily = [];
        private int _firstDay = int.MaxValue;
        private UnixNanos _closedAt;

        public Instrument Instrument { get; } = instrument;

        public decimal Close { get; private set; }

        public void Observe(Bar bar)
        {
            Close = bar.Close.Value;
            _closedAt = bar.EventTime;
            if (bar.EventTime.Value % UnixNanos.NanosPerDay == 0)
            {
                int day = (int)(bar.EventTime.Value / UnixNanos.NanosPerDay);
                _daily[day] = Close;
                _firstDay = Math.Min(_firstDay, day);
            }
        }

        /// <summary>A coin without a candle in the last day is halted: it is neither traded nor given a weight.</summary>
        public bool IsTrading(int day) => _closedAt.Value > (day - 1) * UnixNanos.NanosPerDay;

        /// <summary>
        /// The midnight closes from <paramref name="days"/> days ago until today, or null when the coin is younger than
        /// that. A missing close repeats the one before it.
        /// </summary>
        public decimal[]? Closes(int day, int days)
        {
            if (day - days < _firstDay)
            {
                return null;
            }

            decimal[] closes = new decimal[days + 1];
            int back = day - days;
            while (!_daily.ContainsKey(back))
            {
                back--;
            }

            closes[0] = _daily[back];
            for (int i = 1; i <= days; i++)
            {
                closes[i] = _daily.GetValueOrDefault(day - days + i, closes[i - 1]);
            }

            return closes;
        }
    }
}

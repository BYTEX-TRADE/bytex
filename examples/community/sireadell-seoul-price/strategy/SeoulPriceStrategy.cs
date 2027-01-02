using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Sireadell.SeoulPrice;

/// <summary>
/// Once a week, sells Binance perpetuals of the coins that Korean buyers pay more for than usual and buys those they pay
/// less for than usual, the same number of dollars on each side.
/// </summary>
/// <remarks>
/// Upbit is only read. All orders go to Binance, and fill at the open of the next 8 hour candle. Candles of 8 hours are
/// used because funding is paid every 8 hours: a position opened at midnight is there for the payment at 08:00.
/// </remarks>
public sealed class SeoulPriceStrategy : Strategy<SeoulPriceConfig>
{
    private const long Day = 86_400_000_000_000L;
    private const decimal Spend = 0.98m;
    private const decimal MinOrder = 10m;

    private static readonly Venue Binance = new("BINANCE");
    private static readonly Venue Upbit = new("UPBIT");

    private readonly Feed[] _binance;
    private readonly Feed[] _seoul;
    private readonly Feed[] _feeds;
    private readonly DateOnly _tradeFrom;
    private readonly List<Closes> _days = [];
    private decimal[]? _target;
    private bool _due;
    private long _pending = -1;
    private long _ended = -1;

    public SeoulPriceStrategy(SeoulPriceConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Coins is not { Count: >= 3 } || config.Coins.Contains("BTC") || config.Coins.Distinct(StringComparer.Ordinal).Count() != config.Coins.Count)
        {
            throw new ArgumentException("Coins must be three or more different coins, without BTC.", nameof(config));
        }

        if (config.Band is not (>= 0 and < 1))
        {
            throw new ArgumentException("Band must be from 0 to below 1.", nameof(config));
        }

        string[] codes = ["BTC", .. config.Coins];
        _binance = [.. codes.Select(c => new Feed(new CandleSeries(new MarketKey(new Symbol(c + "USDT-PERP"), Binance), new SamplingRule(8, SamplingMethod.Hour, PriceType.Last))))];
        _seoul = [.. codes.Select(c => new Feed(new CandleSeries(new MarketKey(new Symbol("KRW-" + c), Upbit), new SamplingRule(1, SamplingMethod.Day, PriceType.Last))))];
        _feeds = [.. _binance, .. _seoul];
        _tradeFrom = DateOnly.ParseExact(config.TradeFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>The shares last asked for, in the order of the coins. Null before the first decision.</summary>
    public IReadOnlyList<decimal>? Target => _target;

    protected override void OnStart()
    {
        foreach (Feed feed in _feeds)
        {
            feed.Instrument = Cache.Instrument(feed.Series.MarketKey);
            if (feed.Instrument is null)
            {
                Log.LogError("{Market} is not in the run. No data will be subscribed.", feed.Series.MarketKey);
                return;
            }
        }

        foreach (Feed feed in _feeds)
        {
            SubscribeBars(feed.Series);
        }
    }

    protected override void OnBar(Bar bar)
    {
        Feed? feed = Array.Find(_feeds, f => f.Series == bar.CandleSeries);
        if (feed is null)
        {
            return;
        }

        long at = bar.EventTime.Value;
        if (_pending > _ended && at > _pending)
        {
            // Time went on and a candle of that midnight never came. Its last price stands in, and nothing is traded on it.
            EndOfDay(_pending, complete: false);
        }

        feed.At = at;
        feed.Close = bar.Close.Value;
        if (at % Day == 0 && at > _ended)
        {
            _pending = at;
            if (_feeds.All(f => f.At == at))
            {
                EndOfDay(at, complete: true);
            }
        }
    }

    private void EndOfDay(long at, bool complete)
    {
        _ended = at;
        if (_feeds.Any(f => f.Close <= 0m))
        {
            return;
        }

        _days.Add(new Closes([.. _seoul.Select(f => (double)f.Close)], [.. _binance.Select(f => (double)f.Close)]));
        if (_days.Count > Crowd.Usual)
        {
            _days.RemoveAt(0);
        }

        // A candle is stamped with the moment it ends, which is the start of the next day.
        DateOnly day = DateOnly.FromDateTime(DateTime.UnixEpoch.AddTicks((at - Day) / 100));
        if (day < _tradeFrom || _days.Count < Crowd.Usual)
        {
            return;
        }

        _due |= day.DayOfWeek == DayOfWeek.Sunday;
        if (_due && complete)
        {
            _due = false;
            _target = Crowd.Shares(_days, Config.Mode);
            Trade();
        }
    }

    private void Trade()
    {
        if (Portfolio.Account(Binance)?.BalanceTotal(Currencies.USDT) is not { } balance)
        {
            return;
        }

        Feed[] coins = _binance[1..];
        decimal[] held = [.. coins.Select(f => Cache.PositionsOpen(marketKey: f.Series.MarketKey, strategyId: StrategyId).Sum(p => p.SignedQuantity))];
        decimal open = coins.SelectMany(f => Cache.PositionsOpen(marketKey: f.Series.MarketKey, strategyId: StrategyId).Select(p => p.SignedQuantity * (f.Close - p.AvgPxOpen))).Sum();
        decimal equity = balance.Amount + open;
        if (equity <= 0m)
        {
            return;
        }

        for (int i = 0; i < coins.Length; i++)
        {
            Feed coin = coins[i];
            if (coin.Order is { IsClosed: false })
            {
                CancelOrder(coin.Order);
            }

            coin.Order = null;
            bool leave = _target![i] == 0m && held[i] != 0m;
            decimal change = (_target[i] * Spend * equity / coin.Close) - held[i];
            decimal value = Math.Abs(change) * coin.Close;
            if (!leave && (value < MinOrder || value < Config.Band * equity))
            {
                continue;
            }

            decimal step = coin.Instrument!.SizeIncrement.Value;
            decimal size = leave ? Math.Abs(held[i]) : Math.Floor(Math.Abs(change) / step) * step;
            if (size > 0m)
            {
                coin.Order = OrderFactory.MarketToLimit(coin.Series.MarketKey, change > 0m ? OrderSide.Buy : OrderSide.Sell, coin.Instrument.MakeQuantity(size), TimeInForce.AtTheOpen, reduceOnly: leave);
                SubmitOrder(coin.Order);
            }
        }
    }

    protected override void OnStop()
    {
        // The positions are kept: closing them is a decision for the owner of the account. Only open orders go.
        foreach (Feed feed in _binance.Where(f => f.Order is { IsClosed: false }))
        {
            CancelOrder(feed.Order!);
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        Saved saved = new([.. _days], [.. _feeds.Select(f => f.At)], [.. _feeds.Select(f => f.Close)], _target, _due, _pending, _ended);
        return new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["state"] = JsonSerializer.SerializeToUtf8Bytes(saved) };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue("state", out byte[]? bytes) || JsonSerializer.Deserialize<Saved>(bytes) is not { } saved || saved.At.Length != _feeds.Length)
        {
            return;
        }

        _days.Clear();
        _days.AddRange(saved.Days);
        for (int i = 0; i < _feeds.Length; i++)
        {
            _feeds[i].At = saved.At[i];
            _feeds[i].Close = saved.Close[i];
        }

        (_target, _due, _pending, _ended) = (saved.Target, saved.Due, saved.Pending, saved.Ended);
    }

    private sealed record Saved(Closes[] Days, long[] At, decimal[] Close, decimal[]? Target, bool Due, long Pending, long Ended);

    private sealed class Feed(CandleSeries series)
    {
        public CandleSeries Series { get; } = series;

        public Instrument? Instrument { get; set; }

        public Order? Order { get; set; }

        public long At { get; set; } = -1;

        public decimal Close { get; set; }
    }
}

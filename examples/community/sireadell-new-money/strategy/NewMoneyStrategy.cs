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

namespace Sireadell.NewMoney;

/// <summary>
/// Once a week, follows the four week move of each coin's perpetual, up or down, if the number of open contracts grew
/// over the same four weeks, and holds nothing in that coin if it did not.
/// </summary>
/// <remarks>
/// The counts come in as candles of a second venue, CONTRACTS, where nothing is traded. All orders go to Binance, and fill at
/// the open of the next 8 hour candle. Candles of 8 hours are used because funding is paid every 8 hours: a position opened at
/// midnight is there for the payment at 08:00.
/// </remarks>
public sealed class NewMoneyStrategy : Strategy<NewMoneyConfig>
{
    private const long Day = 86_400_000_000_000L;
    private const decimal Spend = 0.98m;
    private const decimal MinOrder = 10m;

    private static readonly Venue Binance = new("BINANCE");
    private static readonly Venue Contracts = new("CONTRACTS");

    private readonly Feed[] _coins;
    private readonly Feed[] _open;
    private readonly Feed[] _feeds;
    private readonly DateOnly _tradeFrom;
    private readonly List<Week> _weeks = [];
    private int[] _target;
    private long _sunday = -1;
    private bool _due;

    public NewMoneyStrategy(NewMoneyConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Coins is not { Count: >= 1 } || config.Coins.Distinct(StringComparer.Ordinal).Count() != config.Coins.Count)
        {
            throw new ArgumentException("Coins must be one or more different coins.", nameof(config));
        }

        if (config.Band is not (>= 0 and < 1))
        {
            throw new ArgumentException("Band must be from 0 to below 1.", nameof(config));
        }

        _coins = [.. config.Coins.Select(c => new Feed(new CandleSeries(new MarketKey(new Symbol(c + "USDT-PERP"), Binance), new SamplingRule(8, SamplingMethod.Hour, PriceType.Last))))];
        _open = [.. config.Coins.Select(c => new Feed(new CandleSeries(new MarketKey(new Symbol(c + "-OPEN"), Contracts), new SamplingRule(1, SamplingMethod.Day, PriceType.Last))))];
        _feeds = [.. _coins, .. _open];
        _target = new int[config.Coins.Count];
        _tradeFrom = DateOnly.ParseExact(config.TradeFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>1, -1 or 0 for each coin, as last decided.</summary>
    public IReadOnlyList<int> Target => _target;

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
        if (_sunday >= 0 && at > _sunday)
        {
            // Time went on and some reading of that Sunday never came. The week counts without it.
            EndOfWeek();
        }

        feed.At = at;
        feed.Close = bar.Close.Value;
        if (at % Day == 0 && Ended(at).DayOfWeek == DayOfWeek.Sunday)
        {
            _sunday = at;
            if (_feeds.All(f => f.At == at))
            {
                EndOfWeek();
            }
        }

        // Orders go out only when every future's candle of this moment is in, so none can fill at an open that is past.
        if (_due && _coins.All(f => f.At == at))
        {
            _due = false;
            Trade();
        }
    }

    /// <summary>A candle is stamped with the moment it ends, which at midnight is the start of the next day.</summary>
    private static DateOnly Ended(long at) => DateOnly.FromDateTime(DateTime.UnixEpoch.AddTicks((at - Day) / 100));

    private void EndOfWeek()
    {
        long at = _sunday;
        _sunday = -1;
        Week now = new([.. _coins.Select(f => Reading(f, at))], [.. _open.Select(f => Reading(f, at))]);
        _weeks.Add(now);
        if (_weeks.Count <= Money.Back)
        {
            return;
        }

        Week then = _weeks[0];
        _weeks.RemoveAt(0);
        if (Ended(at) >= _tradeFrom)
        {
            _target = Money.Directions(then, now, _target, Config.Mode);
            _due = true;
        }

        static decimal? Reading(Feed feed, long at) => feed.At == at && feed.Close > 0m ? feed.Close : null;
    }

    private void Trade()
    {
        if (Portfolio.Account(Binance)?.BalanceTotal(Currencies.USDT) is not { } balance)
        {
            return;
        }

        decimal[] held = [.. _coins.Select(f => Cache.PositionsOpen(marketKey: f.Series.MarketKey, strategyId: StrategyId).Sum(p => p.SignedQuantity))];
        decimal open = _coins.SelectMany(f => Cache.PositionsOpen(marketKey: f.Series.MarketKey, strategyId: StrategyId).Select(p => p.SignedQuantity * (f.Close - p.AvgPxOpen))).Sum();
        decimal equity = balance.Amount + open;
        if (equity <= 0m)
        {
            return;
        }

        for (int i = 0; i < _coins.Length; i++)
        {
            Feed coin = _coins[i];
            if (coin.Order is { IsClosed: false })
            {
                CancelOrder(coin.Order);
            }

            coin.Order = null;
            bool leave = _target[i] == 0 && held[i] != 0m;
            decimal change = (_target[i] * Spend * equity / _coins.Length / coin.Close) - held[i];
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
        foreach (Feed feed in _coins.Where(f => f.Order is { IsClosed: false }))
        {
            CancelOrder(feed.Order!);
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        Saved saved = new([.. _weeks], [.. _feeds.Select(f => f.At)], [.. _feeds.Select(f => f.Close)], _target, _sunday, _due);
        return new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["state"] = JsonSerializer.SerializeToUtf8Bytes(saved) };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue("state", out byte[]? bytes) || JsonSerializer.Deserialize<Saved>(bytes) is not { } saved || saved.At.Length != _feeds.Length)
        {
            return;
        }

        _weeks.Clear();
        _weeks.AddRange(saved.Weeks);
        for (int i = 0; i < _feeds.Length; i++)
        {
            _feeds[i].At = saved.At[i];
            _feeds[i].Close = saved.Close[i];
        }

        (_target, _sunday, _due) = (saved.Target, saved.Sunday, saved.Due);
    }

    private sealed record Saved(Week[] Weeks, long[] At, decimal[] Close, int[] Target, long Sunday, bool Due);

    private sealed class Feed(CandleSeries series)
    {
        public CandleSeries Series { get; } = series;

        public Instrument? Instrument { get; set; }

        public Order? Order { get; set; }

        public long At { get; set; } = -1;

        public decimal Close { get; set; }
    }
}

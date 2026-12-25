using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Square4.SafetyInNumbers;

/// <summary>Which dips to buy. The strategy is <see cref="Shared"/>; the other two exist to be compared with it.</summary>
public enum DipKind
{
    /// <summary>The other coins are down too, so it is USDT that moved.</summary>
    Shared,

    /// <summary>Only this coin is down, so its issuer may be in trouble.</summary>
    Alone,

    /// <summary>Every dip.</summary>
    All,
}

public sealed record SafetyInNumbersConfig : StrategyConfig
{
    /// <summary>One candle series per stablecoin, all quoted in USDT and all of the same length.</summary>
    public required IReadOnlyList<CandleSeries> CandleSeries { get; init; }

    public DipKind Buy { get; init; } = DipKind.Shared;

    /// <summary>How far below 1 a coin must close. The others' median must be at least half as far below.</summary>
    public decimal Dip { get; init; } = 0.005m;

    /// <summary>With fewer other coins than this there is nothing to compare with, so nothing is bought.</summary>
    public int MinOthers { get; init; } = 2;

    /// <summary>Everything bought is offered at this price straight away.</summary>
    public decimal SellAt { get; init; } = 0.999m;

    /// <summary>
    /// A held coin that closes here or lower while the others are fine is sold and never bought again. One that is not held
    /// must first close at <see cref="SellAt"/> again.
    /// </summary>
    public decimal LeaveAt { get; init; } = 0.97m;

    public int MaxDays { get; init; } = 30;

    public int BuyOrderMinutes { get; init; } = 60;

    /// <summary>Most of the account that may sit in one coin, in percent. It is also what a coin going to zero costs.</summary>
    public decimal CoinPercent { get; init; } = 10m;

    /// <summary>Most of the account that may be invested at once, in percent.</summary>
    public decimal TotalPercent { get; init; } = 50m;

    /// <summary>Largest buy as a percentage of what the coin traded in the last 24 hours.</summary>
    public decimal VolumePercent { get; init; } = 1m;

    /// <summary>Set aside for the buying fee, in percent.</summary>
    public decimal FeePercent { get; init; } = 0.1m;

    /// <summary>How long after a candle closes to wait for the other coins' candles before deciding.</summary>
    public int GatherSeconds { get; init; } = 5;
}

/// <summary>
/// Buys a stablecoin below one dollar, but only when the other stablecoins are below it as well.
/// The README explains the idea and what it does not prove.
/// </summary>
public sealed class SafetyInNumbersStrategy : Strategy<SafetyInNumbersConfig>
{
    private const string BuyTag = "buy";
    private const string Decide = "decide";

    private readonly List<Coin> _coins = [];
    private readonly Dictionary<MarketKey, Coin> _byKey = [];
    private UnixNanos _candleTime;

    public SafetyInNumbersStrategy(SafetyInNumbersConfig config)
        : base(config)
    {
    }

    protected override void OnStart()
    {
        foreach (CandleSeries series in Config.CandleSeries)
        {
            if (Cache.Instrument(series.MarketKey) is not { } instrument)
            {
                Log.LogError("Instrument {MarketKey} not found, so it is left out", series.MarketKey);
                continue;
            }

            if (!_byKey.TryGetValue(series.MarketKey, out Coin? coin))
            {
                coin = new Coin();
                _byKey.Add(series.MarketKey, coin);
            }

            coin.Instrument = instrument;
            _coins.Add(coin);
            SubscribeBars(series);
        }
    }

    protected override void OnBar(Bar bar)
    {
        Coin coin = _byKey[bar.CandleSeries.MarketKey];
        coin.Add(bar);

        // The coins' candles arrive one after another. The rule compares them, so it waits until all are in.
        if (bar.CreatedTime > _candleTime)
        {
            _candleTime = bar.CreatedTime;
            SetTimeAlert(Decide, bar.CreatedTime.Add(TimeSpan.FromSeconds(Config.GatherSeconds)), _ => OnCandlesIn());
        }
    }

    private void OnCandlesIn()
    {
        Coin[] trading = [.. _coins.Where(c => c.Time == _candleTime)];
        foreach (Coin coin in trading)
        {
            if (coin.Close >= Config.SellAt)
            {
                coin.Waiting = false;
            }

            DipKind? kind = Kind(coin, trading);
            if (HeldPosition(coin) is { } position)
            {
                Watch(coin, position, kind);
                continue;
            }

            // A coin can also collapse while nobody holds it. The next shared dip must not buy what is left of it.
            coin.Waiting |= FellAlone(coin, kind);
            if (kind is { } dip && Wanted(coin, dip))
            {
                Buy(coin, dip);
            }
        }
    }

    /// <summary>Null when there are too few other coins to tell.</summary>
    private DipKind? Kind(Coin coin, Coin[] trading)
    {
        decimal[] others = [.. trading.Where(c => c != coin).Select(c => c.Close).Order()];
        if (others.Length < Config.MinOthers)
        {
            return null;
        }

        int middle = others.Length / 2;
        decimal median = others.Length % 2 == 1 ? others[middle] : (others[middle - 1] + others[middle]) / 2m;
        return median <= 1m - (Config.Dip / 2m) ? DipKind.Shared : DipKind.Alone;
    }

    private bool FellAlone(Coin coin, DipKind? kind) => coin.Close <= Config.LeaveAt && kind == DipKind.Alone;

    private bool Wanted(Coin coin, DipKind kind) =>
        (Config.Buy == DipKind.All || Config.Buy == kind)
        && coin.Close <= 1m - Config.Dip
        && !coin.Waiting
        && !coin.Retired
        && !coin.Leaving
        && !HasOrders(coin);

    private void Buy(Coin coin, DipKind kind)
    {
        Venue venue = coin.Instrument.Id.Venue;
        if (Portfolio.Account(venue)?.BalanceTotal(coin.Instrument.QuoteCurrency) is not { } cash)
        {
            return;
        }

        IReadOnlyList<Position> held = Cache.PositionsOpen(venue, strategyId: StrategyId);
        decimal waiting = Working(side: OrderSide.Buy).Sum(o => o.LeavesQuantity.Value * (o.Price?.Value ?? 0m));
        decimal equity = cash.Amount + held.Sum(p => p.Quantity.Value * _byKey[p.MarketKey].Close);
        decimal invested = held.Sum(p => p.Quantity.Value * p.AvgPxOpen) + waiting;

        decimal budget = new[]
        {
            equity * Config.CoinPercent / 100m,
            (equity * Config.TotalPercent / 100m) - invested,
            coin.DayVolume * Config.VolumePercent / 100m,
            (cash.Amount - waiting) / (1m + (Config.FeePercent / 100m)),
        }.Min();

        Quantity quantity = coin.Instrument.MakeQuantity(Math.Max(0m, budget / coin.Close));
        if (quantity.Value * coin.Close < 10m)
        {
            return;
        }

        Log.LogInformation("Buy {Quantity} {MarketKey} at {Price}: the dip is {Kind}", quantity, coin.Instrument.Id, coin.Close, kind);
        SubmitOrder(OrderFactory.Limit(
            coin.Instrument.Id,
            OrderSide.Buy,
            quantity,
            coin.Instrument.MakePrice(coin.Close),
            TimeInForce.Gtd,
            Clock.Timestamp.Add(TimeSpan.FromMinutes(Config.BuyOrderMinutes)),
            tags: [BuyTag, kind.ToString()]));
    }

    private void Watch(Coin coin, Position position, DipKind? kind)
    {
        if (coin.Leaving)
        {
            return;
        }

        bool lostItsCompany = FellAlone(coin, kind);
        bool tooLong = _candleTime.Since(position.TsOpened) >= TimeSpan.FromDays(Config.MaxDays);
        if (!lostItsCompany && !tooLong)
        {
            Protect(coin);
            return;
        }

        Log.LogWarning("Leave {MarketKey} at {Price}: {Reason}", coin.Instrument.Id, coin.Close, lostItsCompany ? "it is falling alone" : "held too long");
        coin.Retired |= lostItsCompany;
        coin.Waiting = true;
        coin.Leaving = true;
        if (HasOrders(coin))
        {
            CancelAllOrders(coin.Instrument.Id);
        }
        else
        {
            SellNow(coin);
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        // The fill arrives before the account has the coins, so the sell follows a second later.
        if (e.OrderSide == OrderSide.Buy && _byKey.TryGetValue(e.MarketKey, out Coin? coin))
        {
            SetTimeAlert($"protect {coin.Instrument.Id}", Clock.Timestamp.Add(TimeSpan.FromSeconds(1)), _ => Protect(coin));
        }
    }

    /// <summary>
    /// Puts up a resting sell for every coin that has none yet. The free balance decides the size, because a live venue
    /// may have taken its fee out of the coins that were bought.
    /// </summary>
    private void Protect(Coin coin)
    {
        if (coin.Leaving || HeldPosition(coin) is not { } position || coin.Instrument.BaseCurrency is not { } currency)
        {
            return;
        }

        decimal offered = Working(coin.Instrument.Id, OrderSide.Sell).Sum(o => o.LeavesQuantity.Value);
        decimal free = Portfolio.Account(coin.Instrument.Id.Venue)?.BalanceFree(currency)?.Amount ?? 0m;
        Quantity quantity = coin.Instrument.MakeQuantity(Math.Max(0m, Math.Min(position.Quantity.Value - offered, free)));
        if (quantity.Value > 0m)
        {
            SubmitOrder(OrderFactory.Limit(coin.Instrument.Id, OrderSide.Sell, quantity, coin.Instrument.MakePrice(Config.SellAt)));
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        // The resting sells hold the coins until the venue has let go of them, so the market sell waits for that.
        if (_byKey.TryGetValue(e.MarketKey, out Coin? coin) && coin.Leaving && !HasOrders(coin))
        {
            SellNow(coin);
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (_byKey.TryGetValue(e.MarketKey, out Coin? coin))
        {
            coin.Leaving = false;
        }
    }

    protected override void OnStop()
    {
        // Resting sells stay: they are the exits of whatever is still held.
        foreach (Coin coin in _coins)
        {
            CancelAllOrders(coin.Instrument.Id, OrderSide.Buy);
        }
    }

    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        ["retired"] = Keys(c => c.Retired),
        ["waiting"] = Keys(c => c.Waiting),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        foreach ((string name, byte[] value) in state)
        {
            foreach (string key in JsonSerializer.Deserialize<string[]>(value) ?? [])
            {
                MarketKey marketKey = MarketKey.Parse(key);
                if (!_byKey.TryGetValue(marketKey, out Coin? coin))
                {
                    coin = new Coin();
                    _byKey.Add(marketKey, coin);
                }

                coin.Retired |= name == "retired";
                coin.Waiting |= name == "waiting";
            }
        }
    }

    private byte[] Keys(Func<Coin, bool> which) =>
        JsonSerializer.SerializeToUtf8Bytes(_byKey.Where(p => which(p.Value)).Select(p => p.Key.ToString()).ToArray());

    private void SellNow(Coin coin)
    {
        if (HeldPosition(coin) is { } position)
        {
            ClosePosition(position);
        }
        else
        {
            coin.Leaving = false;
        }
    }

    private Position? HeldPosition(Coin coin) => Cache.PositionsOpen(marketKey: coin.Instrument.Id, strategyId: StrategyId).FirstOrDefault();

    private bool HasOrders(Coin coin) => Working(coin.Instrument.Id).Any();

    /// <summary>Every order that is not finished, including one that is still on its way to the venue.</summary>
    private IEnumerable<Order> Working(MarketKey? marketKey = null, OrderSide? side = null) =>
        Cache.Orders(marketKey: marketKey, strategyId: StrategyId, side: side).Where(o => !o.IsClosed);

    private sealed class Coin
    {
        private readonly Queue<(UnixNanos Time, decimal Volume)> _day = new();

        public Instrument Instrument { get; set; } = null!;

        public UnixNanos Time { get; private set; }

        public decimal Close { get; private set; }

        /// <summary>Traded in the last 24 hours, in USDT.</summary>
        public decimal DayVolume { get; private set; }

        /// <summary>It fell alone, or was sold without getting back to a dollar, so it must first close there again.</summary>
        public bool Waiting { get; set; }

        /// <summary>It fell alone while held. It is not bought again.</summary>
        public bool Retired { get; set; }

        /// <summary>A market sell is on its way.</summary>
        public bool Leaving { get; set; }

        public void Add(Bar bar)
        {
            Time = bar.CreatedTime;
            Close = bar.Close.Value;
            decimal volume = bar.Close.Value * bar.Volume.Value;
            _day.Enqueue((Time, volume));
            DayVolume += volume;
            while (Time.Since(_day.Peek().Time) >= TimeSpan.FromDays(1))
            {
                DayVolume -= _day.Dequeue().Volume;
            }
        }
    }
}

/// <summary>Lets the Engine load this assembly with <c>--plugins</c>.</summary>
public sealed class SafetyInNumbersPlugin : IPlugin
{
    public string Id => "square-4.safety-in-numbers";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}

using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace BitcoinHurdle;

/// <summary>Makes the strategy loadable with the host's plugins option.</summary>
public sealed class BitcoinHurdlePlugin : IPlugin
{
    public string Id => "community.bitcoin-hurdle";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        // The built-in importable provider finds the strategy by its type name.
    }
}

/// <summary>The settings fixed in RULES.md. The defaults are the submitted ones.</summary>
public sealed record BitcoinHurdleConfig : StrategyConfig
{
    /// <summary>The coins that may be held in each calendar year, for example <c>"2022": ["ETH", "LUNA"]</c>.</summary>
    public required IReadOnlyDictionary<string, IReadOnlyList<string>> Coins { get; init; }

    public string Venue { get; init; } = "BINANCE";

    /// <summary>How many daily closes the average covers.</summary>
    public int AverageDays { get; init; } = 100;

    /// <summary>How far above the average a coin must close to be bought, and below it to be sold.</summary>
    public decimal HurdlePercent { get; init; } = 2m;

    /// <summary>A held coin this far below its last daily close is sold without waiting for the day to end.</summary>
    public decimal CrashPercent { get; init; } = 25m;

    /// <summary>The account is divided into this many equal parts, one per coin.</summary>
    public int Slots { get; init; } = 10;

    /// <summary>The comparison run: buy every listed coin and keep it until it leaves the list.</summary>
    public bool AlwaysHold { get; init; }
}

/// <summary>
/// Holds a coin only while it is beating bitcoin and otherwise waits in bitcoin. Every price, size and result is in BTC.
/// </summary>
public sealed class BitcoinHurdleStrategy : Strategy<BitcoinHurdleConfig>
{
    private const string DailyAlert = "bitcoin-hurdle-day";
    private const string BuyAlert = "bitcoin-hurdle-buy";

    // Candles that close at midnight carry that exact time, so the decision waits until all of them are in,
    // and the purchases wait until the sales have freed their bitcoin.
    private static readonly TimeSpan DecisionDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan BuyDelay = TimeSpan.FromSeconds(2);

    // A pair without a candle for this long is halted or delisted: it cannot be traded and is worth nothing here.
    private static readonly TimeSpan Halted = TimeSpan.FromHours(3);
    private static readonly TimeSpan Dead = TimeSpan.FromDays(2);

    // An average over days with holes in it is not the average the rule names. A few missing days are an outage.
    private const int MissingDaysAllowed = 5;

    // What a purchase leaves unspent when bitcoin, not the slot, is what limits it. It covers the fee and a price that
    // moves while the order is filled over several candles.
    private const decimal CashUse = 0.98m;

    // Less than this share of a slot is not a position worth opening.
    private const decimal SmallestShareOfSlot = 0.1m;

    private readonly SortedDictionary<string, Coin> _coins = new(StringComparer.Ordinal);

    public BitcoinHurdleStrategy(BitcoinHurdleConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.AverageDays, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.Slots, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(config.HurdlePercent);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.CrashPercent);
    }

    protected override void OnStart()
    {
        foreach (string name in Config.Coins.Values.SelectMany(list => list).Distinct(StringComparer.Ordinal))
        {
            MarketKey key = MarketKey.Parse($"bx-market:v2/{Config.Venue}/{name}BTC");
            Instrument instrument = Cache.Instrument(key) ?? throw new InvalidOperationException($"{key} is not in the catalog.");
            _coins.Add(name, new Coin(instrument));
            SubscribeBars(CandleSeries.Parse($"bx-candle:v2/{Config.Venue}/{name}BTC/hour/1/last/provider"));
        }

        ScheduleNextDay();
    }

    protected override void OnBar(Bar bar)
    {
        Coin coin = _coins[bar.MarketKey!.Value.Symbol.Value[..^"BTC".Length]];
        coin.Last = bar;

        if (!Config.AlwaysHold && !coin.Exiting && coin.DailyCloses.Count > 0 && Held(coin) > 0m &&
            bar.Close.Value < coin.DailyCloses[^1].Close * (1m - Config.CrashPercent / 100m))
        {
            Log.LogInformation("{Coin}: crash exit at {Price}, last daily close {Close}", bar.MarketKey, bar.Close, coin.DailyCloses[^1].Close);
            coin.Exiting = true;
        }

        if (coin.Exiting)
        {
            Exit(coin);
        }
    }

    private void ScheduleNextDay()
    {
        DateTime midnight = Clock.Timestamp.ToDateTimeUtc().Date.AddDays(1);
        Clock.SetTimeAlert(DailyAlert, UnixNanos.FromDateTime(midnight + DecisionDelay), _ => Guarded(() => OnDayEnded(midnight)));
    }

    private void OnDayEnded(DateTime midnight)
    {
        DateOnly ended = DateOnly.FromDateTime(midnight.AddDays(-1));
        IReadOnlyList<string> listed = Listed(midnight.Year);

        foreach ((string name, Coin coin) in _coins)
        {
            // The day's close is its last candle. A pair that did not trade that day has none.
            if (coin.Last is { } last && last.EventTime.ToDateTimeUtc() > midnight.AddDays(-1))
            {
                coin.DailyCloses.Add((ended, last.Close.Value));
                if (coin.DailyCloses.Count > Config.AverageDays)
                {
                    coin.DailyCloses.RemoveAt(0);
                }
            }

            if (Held(coin) > 0m && (!listed.Contains(name, StringComparer.Ordinal) || (!Config.AlwaysHold && Side(coin, ended) < 0)))
            {
                coin.Exiting = true;
                Exit(coin);
            }
        }

        Clock.SetTimeAlert(BuyAlert, UnixNanos.FromDateTime(midnight + BuyDelay), _ => Guarded(() => Buy(listed, ended)));
        ScheduleNextDay();
    }

    private void Buy(IReadOnlyList<string> listed, DateOnly ended)
    {
        List<Coin> wanted = listed.Select(name => _coins[name])
            .Where(coin => !coin.Exiting && Held(coin) == 0m && !HasOpenOrders(coin) && Trades(coin, Halted) && (Config.AlwaysHold || Side(coin, ended) > 0))
            .ToList();
        if (wanted.Count == 0)
        {
            return;
        }

        Account account = Cache.AccountForVenue(new Venue(Config.Venue)) ?? throw new InvalidOperationException("The venue has no account.");
        decimal slot = Equity(account) / Config.Slots;

        for (int i = 0; i < wanted.Count; i++)
        {
            // When there is not enough bitcoin for every purchase they share what there is. It is read again for each
            // one, because an earlier purchase may have cost more than its last price suggested.
            Coin coin = wanted[i];
            decimal free = account.BalanceFree(Currencies.BTC)?.Amount ?? 0m;
            decimal spend = Math.Min(slot, free * CashUse / (wanted.Count - i));
            if (spend < slot * SmallestShareOfSlot)
            {
                return;
            }

            Quantity quantity = coin.Instrument.MakeQuantity(spend / coin.Last!.Value.Close.Value);
            if (quantity.Value > 0m)
            {
                SubmitOrder(OrderFactory.Market(coin.Instrument.Id, OrderSide.Buy, quantity));
            }
        }
    }

    /// <summary>Sells what is held. A purchase still being filled is cancelled first, and the sale follows on the next candle.</summary>
    private void Exit(Coin coin)
    {
        if (!Trades(coin, Halted))
        {
            return;
        }

        List<Order> open = Cache.OrdersOpen(marketKey: coin.Instrument.Id).ToList();
        foreach (Order order in open.Where(order => order.IsBuy))
        {
            CancelOrder(order);
        }

        if (HasOpenOrders(coin))
        {
            return;
        }

        decimal held = Held(coin);
        if (held > 0m)
        {
            SubmitOrder(OrderFactory.Market(coin.Instrument.Id, OrderSide.Sell, coin.Instrument.MakeQuantity(held)));
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        foreach (Coin coin in _coins.Values.Where(coin => coin.Instrument.Id == e.MarketKey))
        {
            coin.Exiting = false;
        }
    }

    protected override void OnOrderRejected(OrderRejected e) => Log.LogWarning("Rejected {Order}: {Reason}", e.ClientOrderId, e.Reason);

    protected override void OnOrderDenied(OrderDenied e) => Log.LogWarning("Denied {Order}: {Reason}", e.ClientOrderId, e.Reason);

    /// <summary>1 above the hurdle, -1 below it, 0 in between or when the average cannot be computed.</summary>
    private int Side(Coin coin, DateOnly ended)
    {
        if (coin.DailyCloses.Count < Config.AverageDays || coin.DailyCloses[^1].Day != ended ||
            ended.DayNumber - coin.DailyCloses[0].Day.DayNumber >= Config.AverageDays + MissingDaysAllowed)
        {
            return 0;
        }

        decimal average = coin.DailyCloses.Sum(day => day.Close) / coin.DailyCloses.Count;
        decimal close = coin.DailyCloses[^1].Close;
        return close > average * (1m + Config.HurdlePercent / 100m) ? 1 : close < average * (1m - Config.HurdlePercent / 100m) ? -1 : 0;
    }

    private decimal Equity(Account account) => (account.BalanceTotal(Currencies.BTC)?.Amount ?? 0m) +
        _coins.Values.Where(coin => Trades(coin, Dead)).Sum(coin => Held(coin) * coin.Last!.Value.Close.Value);

    private bool Trades(Coin coin, TimeSpan within) => coin.Last is { } last && Clock.Timestamp - last.EventTime < within;

    private bool HasOpenOrders(Coin coin) => Cache.OrdersOpen(marketKey: coin.Instrument.Id).Any();

    private decimal Held(Coin coin) => Portfolio.NetPosition(coin.Instrument.Id);

    private IReadOnlyList<string> Listed(int year) =>
        Config.Coins.TryGetValue(year.ToString(CultureInfo.InvariantCulture), out IReadOnlyList<string>? listed) ? listed : [];

    private sealed class Coin(Instrument instrument)
    {
        public Instrument Instrument { get; } = instrument;

        public Bar? Last { get; set; }

        public List<(DateOnly Day, decimal Close)> DailyCloses { get; } = [];

        public bool Exiting { get; set; }
    }
}

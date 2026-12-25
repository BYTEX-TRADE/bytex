using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace EnragedPanda69.Umbrella;

public sealed record UmbrellaConfig : StrategyConfig
{
    /// <summary>The coins owned. Each gets the same share of the account on the 1st of every month.</summary>
    public IReadOnlyList<string> Coins { get; init; } = ["BTC", "ETH"];

    /// <summary>Coins of the perpetual sold short for every coin owned.</summary>
    public decimal ShortShare { get; init; } = 0.5m;

    /// <summary>Coins insured with a put for every coin owned.</summary>
    public decimal InsuredShare { get; init; } = 0.5m;

    /// <summary>The strike wanted, as a share of the coin's price.</summary>
    public decimal Strike { get; init; } = 0.90m;
}

/// <summary>
/// For somebody who owns Bitcoin and Ether and wants to go on owning them. Once a month half of every coin is sold short with a
/// perpetual and the other half is insured with a put. Nothing is predicted, and nothing is done in between.
/// </summary>
public sealed class Umbrella : Strategy<UmbrellaConfig>
{
    private UnixNanos _close;

    public Umbrella(UmbrellaConfig config)
        : base(config)
    {
        if (config.ShortShare < 0m || config.InsuredShare < 0m || config.ShortShare + config.InsuredShare > 1m)
        {
            throw new ArgumentException("The two shares must not be negative or add up to more than 1.", nameof(config));
        }

        if (config.Coins.Count == 0 || config.Strike <= 0m)
        {
            throw new ArgumentException("There must be a coin to protect and a strike above zero.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        // Fees belong to the thread a run happens on, and this is the first moment of the run.
        OptionFees.Reset();
        ScheduleNext();
    }

    // One minute past midnight on the 1st, when every price of the close has arrived.
    private void ScheduleNext()
    {
        DateTimeOffset now = Clock.Timestamp.ToDateTimeOffset(), first = new(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset next = now < first.AddMinutes(1) ? first : first.AddMonths(1);
        SetTimeAlert("roll", UnixNanos.FromDateTimeOffset(next.AddMinutes(1)), _ =>
        {
            Roll(next);
            ScheduleNext();
        });
    }

    private void Roll(DateTimeOffset day)
    {
        if (OptionFees.Owed > 0m)
        {
            throw new InvalidOperationException($"Nobody collects the option fees: the venue needs the module '{OptionFees.ModuleName}'.");
        }

        _close = UnixNanos.FromDateTimeOffset(day);
        foreach (Position put in Cache.PositionsOpen().Where(p => p.Instrument is OptionContract))
        {
            Trade(put.Instrument, -put.SignedQuantity);
            if (put.IsOpen)
            {
                throw new InvalidOperationException($"{put.MarketKey} could not be sold at {_close}, and nobody would settle it.");
            }
        }

        decimal worth = Worth();
        foreach (string coin in Config.Coins)
        {
            Protect(coin, worth / Config.Coins.Count, Okx.Expiry(day));
        }
    }

    private void Protect(string coin, decimal budget, DateTimeOffset expiry)
    {
        Instrument spot = Cache.Instrument(Okx.Spot(coin))!, perpetual = Cache.Instrument(Okx.Perpetual(coin))!;
        QuoteTick price = MustQuote(spot.Id);

        // The put comes first and the coins get what it leaves, so nothing is borrowed. The price of a coin is taken with the
        // fees of buying it and of shorting it.
        decimal coinCost = price.Ask.Value * (1m + spot.TakerFee + perpetual.TakerFee), spent = 0m, insured = 0m;
        if (NearestPut(coin, expiry, price.Mid.Value, Config.InsuredShare * budget / coinCost) is var (put, offer))
        {
            decimal putCost = offer.Ask.Value + Okx.OptionFee(price.Mid.Value, offer.Ask.Value);
            Trade(put, put.MakeQuantity(Config.InsuredShare * budget / (coinCost + (Config.InsuredShare * putCost)), roundDown: false).Value);
            insured = Portfolio.NetPosition(put.Id);
            spent = insured * putCost;
        }

        Trade(spot, spot.MakeQuantity((budget - spent) / coinCost).Value - Portfolio.NetPosition(spot.Id));

        // Where no put could be bought, the perpetual covers that part too. It never covers more coins than there are.
        decimal coins = Portfolio.NetPosition(spot.Id), share = Config.ShortShare + (insured > 0m ? 0m : Config.InsuredShare);
        SetShort(perpetual, perpetual.MakeQuantity(coins * share).Value);
        Log.LogInformation("{Close} {Coin} at {Price}: {Coins} owned, {Short} short, {Insured} insured", _close, coin, price.Mid, coins, -Portfolio.NetPosition(perpetual.Id), insured);
    }

    /// <summary>Among the puts that have a price of this moment and enough on offer, the one whose strike is nearest to the one wanted.</summary>
    private (Instrument Put, QuoteTick Offer)? NearestPut(string coin, DateTimeOffset expiry, decimal price, decimal size)
    {
        if (size == 0m)
        {
            return null;
        }

        foreach (OptionContract put in Cache.Instruments().OfType<OptionContract>()
            .Where(o => o.Underlying == coin && o.Kind == OptionKind.Put && o.Expiration == UnixNanos.FromDateTimeOffset(expiry))
            .OrderBy(o => Math.Abs(o.StrikePrice.Value - (Config.Strike * price))).ThenBy(o => o.StrikePrice.Value))
        {
            if (PriceNow(put.Id) is { } offer && offer.Ask.Value > 0m && offer.AskSize.Value >= size)
            {
                return (put, offer);
            }
        }

        Log.LogWarning("No put on {Coin} for {Expiry} has a usable price. The perpetual covers that part until next month", coin, expiry);
        return null;
    }

    // A short is raised only as far as the margin for it is there. A loss not booked yet counts, a gain does not.
    private void SetShort(Instrument perpetual, decimal target)
    {
        decimal more = target + Portfolio.NetPosition(perpetual.Id);
        if (more > 0m)
        {
            MarginAccount account = (MarginAccount)Portfolio.Account(Okx.Venue)!;
            decimal needed = account.CalculateInitialMargin(perpetual, perpetual.MakeQuantity(more), MustQuote(perpetual.Id).Ask).Amount;
            decimal free = Math.Max(0m, account.BalanceFree(Currencies.USDT)!.Value.Amount + Math.Min(0m, Unbooked()));
            if (needed > free)
            {
                Log.LogWarning("The margin is there for {Free} of {Needed} USDT, so {Market} is shorted less than it should be", free, needed, perpetual.Id);
                more *= free / needed;
            }
        }

        Trade(perpetual, -more);
    }

    private void Trade(Instrument instrument, decimal change)
    {
        MustQuote(instrument.Id);
        Quantity size = instrument.MakeQuantity(Math.Abs(change));
        if (!size.IsZero)
        {
            SubmitOrder(OrderFactory.Market(instrument.Id, change > 0m ? OrderSide.Buy : OrderSide.Sell, size));
        }
    }

    /// <summary>The price of the close this roll belongs to, never an older one.</summary>
    private QuoteTick? PriceNow(MarketKey market) => Cache.QuoteTick(market) is { } tick && tick.EventTime == _close ? tick : null;

    private QuoteTick MustQuote(MarketKey market) => PriceNow(market) ?? throw new InvalidOperationException($"{market} has no price at {_close}.");

    /// <summary>What the account would be worth if everything were sold now, less the option fees that are still to be taken.</summary>
    private decimal Worth() => Portfolio.Account(Okx.Venue)!.BalanceTotal(Currencies.USDT)!.Value.Amount + Unbooked() - OptionFees.Owed;

    private decimal Unbooked() => Portfolio.UnrealizedPnls(Okx.Venue).TryGetValue(Currencies.USDT, out Money open) ? open.Amount : 0m;

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (Cache.Instrument(e.MarketKey) is OptionContract put)
        {
            OptionFees.Owe(
                e.LastQty.Value * Okx.OptionFee(Cache.QuoteTick(Okx.Spot(put.Underlying))!.Value.Mid.Value, e.LastPx.Value),
                $"{e.OrderSide} {e.LastQty} {put.Id.Symbol}");
        }
    }

    protected override void OnOrderDenied(OrderDenied e) => Log.LogWarning("{Market}: order not sent: {Reason}", e.MarketKey, e.Reason);

    protected override void OnOrderRejected(OrderRejected e) => Log.LogWarning("{Market}: order refused: {Reason}", e.MarketKey, e.Reason);

    protected override void OnOrderCanceled(OrderCanceled e) => Log.LogWarning("{Market}: not all of the order could be filled", e.MarketKey);
}

/// <summary>The markets used, their sizes, fees and margins. The catalog is written from these, and the tests use them too.</summary>
public static class Okx
{
    public static readonly Venue Venue = new("OKX");

    public static MarketKey Spot(string coin) => new(new Symbol(coin + "-USDT"), Venue);

    public static MarketKey Perpetual(string coin) => new(new Symbol(coin + "-USDT-SWAP"), Venue);

    /// <summary>The last Friday of the month after this one, at 08:00 UTC, when the options of that month end.</summary>
    public static DateTimeOffset Expiry(DateTimeOffset day)
    {
        DateTimeOffset last = new DateTimeOffset(day.Year, day.Month, 1, 8, 0, 0, TimeSpan.Zero).AddMonths(2).AddDays(-1);
        return last.AddDays(-(((int)last.DayOfWeek - (int)DayOfWeek.Friday + 7) % 7));
    }

    /// <summary>What trading an option on one coin costs: 0.03% of the coin's price, but at most an eighth of the option's.</summary>
    public static decimal OptionFee(decimal coinPrice, decimal premium) => Math.Min(0.0003m * coinPrice, 0.125m * premium);

    /// <summary>The coin itself or its perpetual. Setting a tenth of a coin's value aside is what a haircut of 10% does to it as collateral.</summary>
    public static Instrument Market(string coin, bool perpetual)
    {
        InstrumentSpec spec = Spec(perpetual ? Perpetual(coin) : Spot(coin), coin, coin == "BTC" ? (byte)4 : (byte)3) with
        {
            InstrumentClass = perpetual ? InstrumentClass.Swap : InstrumentClass.Spot,
            MakerFee = perpetual ? 0.0005m : 0.001m,
            TakerFee = perpetual ? 0.0005m : 0.001m,
            MarginInit = 0.10m,
            MarginMaint = perpetual ? 0.01m : 0.10m,
        };
        return perpetual ? new CryptoPerpetual(spec) : new CurrencyPair(spec);
    }

    /// <summary>A put on a coin. It is paid for in full and counts for nothing as collateral. Its fee is not a share of its price, so <see cref="OptionFees"/> takes it.</summary>
    public static OptionContract Put(string coin, DateTimeOffset expiry, decimal strike, DateTimeOffset listed) => new(
        Spec(new MarketKey(new Symbol(string.Create(CultureInfo.InvariantCulture, $"{coin}-USD-{expiry:yyMMdd}-{strike:0}-P")), Venue), coin, coin == "BTC" ? (byte)2 : (byte)1) with { MarginInit = 1m, MarginMaint = 1m },
        coin, OptionKind.Put, new Price(strike, 0), UnixNanos.FromDateTimeOffset(listed), UnixNanos.FromDateTimeOffset(expiry), Venue.Value);

    private static InstrumentSpec Spec(MarketKey market, string coin, byte sizeDigits) => new()
    {
        Id = market,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Option,
        BaseCurrency = Currency.FromCode(coin),
        QuoteCurrency = Currencies.USDT,
        PricePrecision = 2,
        PriceIncrement = new Price(0.01m, 2),
        SizePrecision = sizeDigits,
        SizeIncrement = new Quantity(new decimal(1, 0, 0, false, sizeDigits), sizeDigits),
    };
}

/// <summary>
/// Takes the fee of an option trade from the account. The engine charges a share of the amount traded, one rate for the life of an
/// instrument. An option's fee is a share of the coin's price with a cap, so it is another rate at every trade.
/// </summary>
public sealed class OptionFees : ISimulationModule
{
    public const string ModuleName = "optionFees";

    // A run is one thread from its first event to its last, so fees belong to the thread. The strategy clears them on start.
    [ThreadStatic]
    private static List<(decimal Amount, string Reason)>? _owed;

    public string Name => ModuleName;

    /// <summary>Fees of trades that were made and that the account has not paid yet. It pays them with the next thing that happens.</summary>
    public static decimal Owed => _owed?.Sum(f => f.Amount) ?? 0m;

    public static void Reset() => _owed = [];

    public static void Owe(decimal amount, string reason) => (_owed ??= []).Add((amount, reason));

    public void OnTime(UnixNanos now, ISimulatedVenueState venue)
    {
        foreach ((decimal amount, string reason) in _owed ?? [])
        {
            venue.Charge(ModuleName, new Money(-amount, Currencies.USDT), reason, now);
        }

        _owed?.Clear();
    }
}

public sealed class UmbrellaPlugin : IPlugin, ISimulationModuleFactory
{
    public string Id => "enragedpanda69.umbrella";

    public string Version => "1.0.0";

    public IReadOnlyList<string> Names => [OptionFees.ModuleName];

    public void Register(IPluginRegistry registry)
    {
        // The built-in bytex.importable provider finds the strategy by its name, and the venue asks for the module by its own.
    }

    public ISimulationModule Create(string name, IReadOnlyDictionary<string, string> parameters) => new OptionFees();
}

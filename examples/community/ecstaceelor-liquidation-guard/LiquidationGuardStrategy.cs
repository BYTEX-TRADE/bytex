using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace LiquidationGuard;

/// <summary>Makes the strategy loadable with the host's plugins option.</summary>
public sealed class LiquidationGuardPlugin : IPlugin
{
    public string Id => "community.liquidation-guard";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        // The built-in importable provider finds the strategy by its type name.
    }
}

/// <summary>What is done when liquidation gets too near.</summary>
public enum Protection
{
    /// <summary>Sell a part of the position, again and again while the danger lasts.</summary>
    Guard,

    /// <summary>Sell everything at the first sign of danger.</summary>
    Stop,

    /// <summary>Do nothing.</summary>
    None,
}

/// <summary>The settings fixed in RULES.md. The defaults are the submitted ones.</summary>
public sealed record LiquidationGuardConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public Protection Protection { get; init; } = Protection.Guard;

    /// <summary>The value of the position at the start of a trade, as a multiple of the account.</summary>
    public decimal Leverage { get; init; } = 3m;

    /// <summary>How long a trade lasts. The next one opens an hour after it is closed.</summary>
    public int TradeDays { get; init; } = 90;

    /// <summary>How many full days the size of a normal day is averaged over.</summary>
    public int AverageDays { get; init; } = 20;

    /// <summary>Liquidation is too near when it is fewer than this many normal days away.</summary>
    public decimal SafeDays { get; init; } = 4m;

    /// <summary>The share of the position the guard sells each time.</summary>
    public decimal SellShare { get; init; } = 0.25m;
}

/// <summary>
/// Holds a leveraged long and makes it smaller when the price at which the exchange would close it gets too near,
/// measured in normal days of the market.
/// </summary>
public sealed class LiquidationGuardStrategy : Strategy<LiquidationGuardConfig>
{
    private readonly Queue<decimal> _dayRanges = new();
    private Instrument _instrument = null!;
    private Currency _currency = null!;
    private DateTime? _tradeEnds;
    private decimal _high;
    private decimal _low;
    private int _hours;

    public LiquidationGuardStrategy(LiquidationGuardConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.Leverage);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.TradeDays, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.AverageDays, 1);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.SafeDays);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.SellShare);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.SellShare, 1m);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey) ?? throw new InvalidOperationException($"{Config.MarketKey} is not in the catalog.");
        _currency = _instrument.SettlementCurrency;
        SubscribeBars(CandleSeries.Parse($"bx-candle:v2/{Config.MarketKey.Venue.Value}/{Config.MarketKey.Symbol.Value}/hour/1/last/provider"));
    }

    protected override void OnBar(Bar bar)
    {
        DateTime now = bar.EventTime.ToDateTimeUtc();
        MeasureDay(bar, now);

        if (Cache.OrdersOpen(marketKey: Config.MarketKey).Any())
        {
            return; // An order is still being filled. Look again in an hour.
        }

        decimal held = Portfolio.NetPosition(Config.MarketKey);
        if (_tradeEnds is { } ends && now >= ends)
        {
            // The trade is over, also when nothing was left of it. The next one opens an hour later.
            _tradeEnds = null;
            Sell(held);
            return;
        }

        if (_tradeEnds is null)
        {
            Open(bar.Close.Value, now);
            return;
        }

        if (held <= 0m || Config.Protection == Protection.None || !TooNear(bar.Close.Value, held))
        {
            return;
        }

        Sell(Config.Protection == Protection.Stop ? held : held * Config.SellShare);
    }

    /// <summary>Keeps the gap between the high and the low of each full day, as a share of that day's close.</summary>
    private void MeasureDay(Bar bar, DateTime now)
    {
        _high = _hours == 0 ? bar.High.Value : Math.Max(_high, bar.High.Value);
        _low = _hours == 0 ? bar.Low.Value : Math.Min(_low, bar.Low.Value);
        _hours++;
        if (now.TimeOfDay != TimeSpan.Zero)
        {
            return;
        }

        // The candle that closes at midnight is the day's last one.
        if (_hours == 24)
        {
            _dayRanges.Enqueue((_high - _low) / bar.Close.Value);
            if (_dayRanges.Count > Config.AverageDays)
            {
                _dayRanges.Dequeue();
            }
        }

        _hours = 0;
    }

    private void Open(decimal price, DateTime now)
    {
        if (_dayRanges.Count < Config.AverageDays)
        {
            return;
        }

        Quantity quantity = _instrument.MakeQuantity(Equity() * Config.Leverage / price);
        if (quantity.Value > 0m)
        {
            _tradeEnds = now.AddDays(Config.TradeDays);
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, quantity));
        }
    }

    private void Sell(decimal amount)
    {
        Quantity quantity = _instrument.MakeQuantity(amount);
        if (quantity.Value > 0m)
        {
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Sell, quantity, reduceOnly: true));
        }
    }

    private bool TooNear(decimal price, decimal held)
    {
        decimal normalDay = _dayRanges.Sum() / _dayRanges.Count;
        decimal distance = Distance(price, held);
        bool near = distance < Config.SafeDays * normalDay;
        if (near)
        {
            Log.LogInformation("Liquidation is {Distance:P1} away and a normal day is {Day:P1}", distance, normalDay);
        }

        return near;
    }

    /// <summary>
    /// How far the price can fall, as a share of itself, before the account is worth less than the margin the exchange
    /// requires. At a price p the account is worth equity - held x (price - p) and the requirement is rate x held x p.
    /// </summary>
    private decimal Distance(decimal price, decimal held)
    {
        decimal liquidation = (held * price - Equity()) / (held * (1m - _instrument.MaintenanceMarginRate));
        return 1m - liquidation / price;
    }

    private decimal Equity()
    {
        Account account = Portfolio.Account(Config.MarketKey.Venue) ?? throw new InvalidOperationException("The venue has no account.");
        return (account.BalanceTotal(_currency)?.Amount ?? 0m) + (Portfolio.UnrealizedPnl(Config.MarketKey)?.Amount ?? 0m);
    }
}

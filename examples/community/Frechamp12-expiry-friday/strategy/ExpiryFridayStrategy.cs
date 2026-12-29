using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.ExpiryFriday;

/// <summary>Lets the command line find this assembly with <c>--plugins</c>.</summary>
public sealed class ExpiryFridayPlugin : IPlugin
{
    public string Id => "bytex.community.expiry-friday";

    public string Version => typeof(ExpiryFridayPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}

public sealed record ExpiryFridayConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    /// <summary>One-hour candles.</summary>
    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Daily closes in the trend average.</summary>
    public int TrendDays { get; init; } = 100;

    /// <summary>How long before the expiry the strategy steps aside. Zero turns the calendar off.</summary>
    public int HoursBefore { get; init; } = 48;

    /// <summary>Zero for the real expiry, 1 to 27 for a decoy window that many days earlier.</summary>
    public int ShiftDays { get; init; }

    /// <summary>The share of the account a purchase uses.</summary>
    public decimal Exposure { get; init; } = 0.95m;

    /// <summary>No order is sent for a candle that closes before this moment. Earlier candles only fill the average.</summary>
    public DateTimeOffset? TradeFrom { get; init; }
}

/// <summary>
/// Holds a spot coin while its daily trend is up, and holds cash for the last hours before each monthly options expiry.
/// </summary>
/// <remarks>
/// One decision per hourly close, filled at the next candle's open. The candle's own time is the clock; the machine's
/// time is never read.
/// </remarks>
public sealed class ExpiryFridayStrategy : Strategy<ExpiryFridayConfig>
{
    private const long HourNanos = 3_600_000_000_000L;

    private readonly DailyTrend _trend;
    private Instrument? _instrument;
    private Order? _order;
    private DateTimeOffset _lastClose = DateTimeOffset.MinValue;

    public ExpiryFridayStrategy(ExpiryFridayConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentOutOfRangeException.ThrowIfNegative(config.HoursBefore, nameof(config));
        if (config.ShiftDays is < 0 or > 27)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.ShiftDays, "A decoy window moves 0 to 27 days.");
        }

        if (config.Exposure is <= 0m or > 0.99m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.Exposure, "Leave at least 1 % in cash for fees.");
        }

        _trend = new DailyTrend(config.TrendDays);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument?.BaseCurrency is null)
        {
            Log.LogError("{MarketKey} is missing or is not a spot pair. Nothing will trade.", Config.MarketKey);
            _instrument = null;
            return;
        }

        if (!Config.CandleSeries.Spec.IsTimeAggregated || Config.CandleSeries.Spec.IntervalNanos != HourNanos)
        {
            Log.LogError("{CandleSeries} is not a one-hour series. Nothing will trade.", Config.CandleSeries);
            _instrument = null;
            return;
        }

        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        DateTimeOffset now = bar.EventTime.ToDateTimeOffset();
        if (_instrument is null || bar.IsRevision || now <= _lastClose)
        {
            return;
        }

        _lastClose = now;
        _trend.Update(now, bar.Close.Value);
        if (_trend.IsUp is not { } up || now < Config.TradeFrom || _order is { IsClosed: false }
            || Portfolio.Account(Config.MarketKey.Venue) is not { } account)
        {
            return;
        }

        bool hold = up && !ExpiryCalendar.InWindow(now, Config.HoursBefore, Config.ShiftDays);
        Quantity coin = _instrument.MakeQuantity(account.BalanceTotal(_instrument.BaseCurrency!)?.Amount ?? 0m);
        bool holding = IsTradable(coin);
        if (hold && !holding)
        {
            decimal cash = account.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
            Send(OrderSide.Buy, _instrument.MakeQuantity(cash * Config.Exposure / bar.Close.Value), "enter");
        }
        else if (!hold && holding)
        {
            Send(OrderSide.Sell, coin, up ? "expiry" : "trend");
        }
    }

    private void Send(OrderSide side, Quantity quantity, string reason)
    {
        if (!IsTradable(quantity))
        {
            return;
        }

        _order = OrderFactory.MarketToLimit(Config.MarketKey, side, quantity, TimeInForce.AtTheOpen, tags: [reason]);
        SubmitOrder(_order);
    }

    private bool IsTradable(Quantity quantity) =>
        quantity.Value > 0m && (_instrument!.MinQuantity is not { } min || quantity.Value >= min.Value);

    protected override void OnStop()
    {
        if (_instrument is not null)
        {
            CancelAllOrders(Config.MarketKey);
        }
    }
}

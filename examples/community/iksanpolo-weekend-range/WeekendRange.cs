using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Bytex.Community.WeekendRange;

public sealed class WeekendRangePlugin : IPlugin
{
    public string Id => "bytex.community.weekend-range";
    public string Version => typeof(WeekendRangePlugin).Assembly.GetName().Version!.ToString();

    public void Register(IPluginRegistry registry)
    {
    }
}

public sealed record WeekendRangeConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
    public decimal TradeSize { get; init; } = 0.01m;
}

/// <summary>Trades a Monday close above the preceding complete UTC weekend range.</summary>
public sealed class WeekendRangeStrategy(WeekendRangeConfig config) : Strategy<WeekendRangeConfig>(config)
{
    private Instrument? _instrument;
    private DateTimeOffset? _lastClose;
    private DateTimeOffset? _weekendStart;
    private int _weekendBars;
    private decimal _high;
    private decimal _low;
    private DateTimeOffset? _entryDay;
    private decimal _exitThreshold;

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            throw new InvalidOperationException($"Missing instrument {Config.MarketKey}.");
        }

        if (Config.TradeSize <= 0 || Config.CandleSeries.MarketKey != Config.MarketKey)
        {
            throw new ArgumentException("Use a positive trade size and a candle series matching the market.");
        }

        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        DateTimeOffset closeTime = bar.EventTime.ToDateTimeOffset();
        if (bar.IsRevision || closeTime <= _lastClose ||
            closeTime.Ticks % TimeSpan.TicksPerHour != 0)
        {
            return;
        }

        _lastClose = closeTime;
        DateTimeOffset openTime = closeTime.AddHours(-1);
        DateTimeOffset day = new(openTime.Date, TimeSpan.Zero);

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            if (_entryDay is { } entryDay &&
                (closeTime >= entryDay.AddDays(1) || bar.Close.Value <= _exitThreshold))
            {
                CloseAllPositions(Config.MarketKey);
            }

            return;
        }

        if (openTime.DayOfWeek == DayOfWeek.Saturday && openTime.Hour == 0)
        {
            _weekendStart = day;
            _weekendBars = 0;
            _high = bar.High.Value;
            _low = bar.Low.Value;
        }

        if (_weekendStart is not { } weekendStart)
        {
            return;
        }

        if (openTime < weekendStart.AddDays(2))
        {
            if (openTime == weekendStart.AddHours(_weekendBars))
            {
                _high = Math.Max(_high, bar.High.Value);
                _low = Math.Min(_low, bar.Low.Value);
                _weekendBars++;
            }

            return;
        }

        if (_weekendBars == 48 && day == weekendStart.AddDays(2) && _entryDay != day &&
            closeTime < day.AddDays(1) && bar.Close.Value > _high && Portfolio.IsFlat(Config.MarketKey))
        {
            _entryDay = day;
            _exitThreshold = _low + (_high - _low) / 2m;
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy,
                _instrument!.MakeQuantity(Config.TradeSize)));
        }
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}

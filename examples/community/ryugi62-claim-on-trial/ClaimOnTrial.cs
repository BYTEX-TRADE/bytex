using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Ryugi62.ClaimOnTrial;

public sealed record ClaimOnTrialConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Bars in the channel whose high a close has to clear.</summary>
    public int ChannelBars { get; init; } = 20;

    public int AtrBars { get; init; } = 20;

    /// <summary>Distance of both the stop and the target from the signal close, in ATRs. That distance is the risk.</summary>
    public decimal RiskAtrs { get; init; } = 2m;

    /// <summary>Percent of the free quote balance lost if the stop is hit, before fees and slippage.</summary>
    public decimal RiskPercent { get; init; } = 0.5m;

    /// <summary>Most of the free quote balance one position may use, in percent.</summary>
    public decimal MaxBalancePercent { get; init; } = 25m;

    /// <summary>The claim on trial: average net return per trade, as a multiple of the risk.</summary>
    public decimal Claim { get; init; } = 0.25m;

    public decimal Stake { get; init; } = 0.25m;

    /// <summary>Largest chance of ever stopping a strategy whose claim is true.</summary>
    public decimal FalseStop { get; init; } = 0.10m;

    /// <summary>False keeps trading after the claim is refuted. It exists to measure what stopping was worth.</summary>
    public bool StopWhenRefuted { get; init; } = true;
}

/// <summary>
/// Buys a channel breakout with a stop and a target at equal distance, and stops for good when its own closed
/// trades have refuted the average return it claims to make.
/// </summary>
public sealed class ClaimOnTrial : Strategy<ClaimOnTrialConfig>
{
    private const string StateKey = "claim";

    private readonly DonchianChannel _channel;
    private readonly AverageTrueRange _atr;
    private readonly ClaimTest _test;
    private Instrument? _instrument;
    private decimal _riskAmount;

    public ClaimOnTrial(ClaimOnTrialConfig config)
        : base(config)
    {
        _channel = new DonchianChannel(config.ChannelBars, excludeCurrent: true);
        _atr = new AverageTrueRange(config.AtrBars);
        _test = new ClaimTest(config.Claim, config.Stake, config.FalseStop);
    }

    public ClaimTest Test => _test;

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _channel);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || !_channel.IsInitialized || !_atr.IsInitialized || (_test.Refuted && Config.StopWhenRefuted)
            || !Portfolio.IsFlat(Config.MarketKey) || Cache.OrdersOpen(marketKey: Config.MarketKey).Count > 0)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal distance = _atr.Value * Config.RiskAtrs;
        if (close <= _channel.Upper || distance <= 0m || distance >= close)
        {
            return;
        }

        decimal free = Cache.AccountForVenue(_instrument.Venue)?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
        decimal size = Math.Min(free * Config.RiskPercent / 100m / distance, free * Config.MaxBalancePercent / 100m / close);
        size = Math.Floor(size / _instrument.SizeIncrement.Value) * _instrument.SizeIncrement.Value;
        if (size <= 0m || size < (_instrument.MinQuantity?.Value ?? 0m))
        {
            return;
        }

        _riskAmount = size * distance;
        SubmitOrderList(OrderFactory.BracketOrder(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(size),
            _instrument.MakePrice(close - distance), _instrument.MakePrice(close + distance), takeProfitPostOnly: false));
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (_riskAmount <= 0m)
        {
            return;
        }

        bool before = _test.Refuted;
        decimal result = e.RealizedPnl.Amount / _riskAmount;
        _test.Add(result);
        if (_test.Refuted && !before)
        {
            Log.LogWarning("Claim of {Claim}R a trade refuted after {Trades} trades (evidence {Evidence}). No new entries: {Stopped}.",
                Config.Claim, _test.Trades, decimal.Round(_test.Evidence, 2), Config.StopWhenRefuted);
        }
    }

    protected override IDictionary<string, byte[]> OnSave() =>
        new Dictionary<string, byte[]>(StringComparer.Ordinal) { [StateKey] = Encoding.UTF8.GetBytes(_test.Save()) };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (state.TryGetValue(StateKey, out byte[]? saved))
        {
            _test.Load(Encoding.UTF8.GetString(saved));
        }
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}

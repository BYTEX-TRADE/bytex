using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Lords001.ThreeVotes;

public sealed class ThreeVotesPlugin : IPlugin
{
    public string Id => "lords-001.three-votes";

    public string Version => "1.0.0";

    // The strategy is named by its type in backtest.json, through the engine's own importable provider.
    public void Register(IPluginRegistry registry)
    {
    }
}

public sealed record ThreeVotesConfig : StrategyConfig
{
    /// <summary>BTC in USDT: the market that is traded.</summary>
    public required CandleSeries Bitcoin { get; init; }

    /// <summary>USDC in USDT: how far the two digital dollars have drifted apart.</summary>
    public required CandleSeries DigitalDollar { get; init; }

    /// <summary>BTC in US dollars on an exchange where Americans trade.</summary>
    public required CandleSeries AmericanBitcoin { get; init; }

    /// <summary>Days in the average that says how things are now.</summary>
    public int NowDays { get; init; } = 7;

    /// <summary>Days in the average that says what is usual.</summary>
    public int UsualDays { get; init; } = 90;

    /// <summary>Days over which upward and downward moves are compared.</summary>
    public int MoveDays { get; init; } = 30;

    /// <summary>Votes needed to hold bitcoin.</summary>
    public int VotesNeeded { get; init; } = 2;

    /// <summary>Share of the free USDT spent on an entry. The rest covers the fee.</summary>
    public decimal Allocation { get; init; } = 0.95m;

    // Each vote can be switched off, to see what it adds.
    public bool CountCalmDollar { get; init; } = true;

    public bool CountAmericanBuyers { get; init; } = true;

    public bool CountGoodMoves { get; init; } = true;
}

/// <summary>
/// Holds bitcoin while enough of three daily votes say so, and USDT otherwise: the digital dollars are calm, Americans are
/// paying more than usual, and the upward moves of the last month outweigh the downward ones.
/// </summary>
public sealed class ThreeVotes : Strategy<ThreeVotesConfig>
{
    private readonly SimpleMovingAverage _gapNow;
    private readonly SimpleMovingAverage _gapUsual;
    private readonly SimpleMovingAverage _premiumNow;
    private readonly SimpleMovingAverage _premiumUsual;
    private readonly SimpleMovingAverage _upward;
    private readonly SimpleMovingAverage _downward;
    private readonly Dictionary<CandleSeries, Bar> _latest = [];
    private Instrument? _bitcoin;
    private decimal? _previousClose;

    public ThreeVotes(ThreeVotesConfig config)
        : base(config)
    {
        _gapNow = new SimpleMovingAverage(config.NowDays);
        _gapUsual = new SimpleMovingAverage(config.UsualDays);
        _premiumNow = new SimpleMovingAverage(config.NowDays);
        _premiumUsual = new SimpleMovingAverage(config.UsualDays);
        _upward = new SimpleMovingAverage(config.MoveDays);
        _downward = new SimpleMovingAverage(config.MoveDays);
    }

    protected override void OnStart()
    {
        _bitcoin = Cache.Instrument(Config.Bitcoin.MarketKey);
        if (_bitcoin is null)
        {
            Log.LogError("Instrument {MarketKey} not found. Nothing will be traded.", Config.Bitcoin.MarketKey);
            return;
        }

        SubscribeBars(Config.Bitcoin);
        SubscribeBars(Config.DigitalDollar);
        SubscribeBars(Config.AmericanBitcoin);
    }

    protected override void OnBar(Bar bar)
    {
        _latest[bar.CandleSeries] = bar;

        // The three bars of a day close at the same moment and arrive one after another. Decide once, on the last of them,
        // so that no vote is counted from a day the others have not finished. A day with a bar missing is skipped.
        if (_latest.Count == 3 && _latest.Values.All(b => b.EventTime == bar.EventTime))
        {
            OnDay(_latest[Config.Bitcoin].Close.Value, _latest[Config.DigitalDollar].Close.Value, _latest[Config.AmericanBitcoin].Close.Value);
        }
    }

    private void OnDay(decimal bitcoin, decimal digitalDollar, decimal americanBitcoin)
    {
        decimal gap = Math.Abs(digitalDollar - 1m);
        _gapNow.UpdateRaw(gap);
        _gapUsual.UpdateRaw(gap);

        // The American price is in dollars and the other in USDT. USDC stands in for the dollar to put both in USDT.
        decimal premium = americanBitcoin * digitalDollar / bitcoin - 1m;
        _premiumNow.UpdateRaw(premium);
        _premiumUsual.UpdateRaw(premium);

        if (_previousClose is { } previous)
        {
            decimal move = bitcoin / previous - 1m;
            _upward.UpdateRaw(move > 0m ? move * move : 0m);
            _downward.UpdateRaw(move < 0m ? move * move : 0m);
        }

        _previousClose = bitcoin;
        if (!_gapUsual.IsInitialized || !_premiumUsual.IsInitialized || !_upward.IsInitialized)
        {
            return;
        }

        bool calmDollar = _gapNow.Value <= _gapUsual.Value;
        bool americanBuyers = _premiumNow.Value > _premiumUsual.Value;
        bool goodMoves = _upward.Value > _downward.Value;
        int votes = (Config.CountCalmDollar && calmDollar ? 1 : 0)
            + (Config.CountAmericanBuyers && americanBuyers ? 1 : 0)
            + (Config.CountGoodMoves && goodMoves ? 1 : 0);

        if (votes >= Config.VotesNeeded && Portfolio.IsFlat(Config.Bitcoin.MarketKey))
        {
            Buy(bitcoin, votes);
        }
        else if (votes < Config.VotesNeeded && Portfolio.IsNetLong(Config.Bitcoin.MarketKey))
        {
            CloseAllPositions(Config.Bitcoin.MarketKey);
        }
    }

    private void Buy(decimal price, int votes)
    {
        decimal free = Portfolio.Account(Config.Bitcoin.MarketKey.Venue)?.BalanceFree(_bitcoin!.QuoteCurrency)?.Amount ?? 0m;
        decimal size = free * Config.Allocation / price;
        if (_bitcoin!.MinQuantity is { } minimum && size < minimum.Value)
        {
            return;
        }

        Log.LogInformation("{Votes} votes: buying {Size} at about {Price}", votes,
            size.ToString("F5", CultureInfo.InvariantCulture), price.ToString(CultureInfo.InvariantCulture));
        SubmitOrder(OrderFactory.Market(_bitcoin.Id, OrderSide.Buy, _bitcoin.MakeQuantity(size)));
    }

    protected override void OnStop()
    {
        if (_bitcoin is not null)
        {
            CancelAllOrders(_bitcoin.Id);
            CloseAllPositions(_bitcoin.Id);
        }
    }
}

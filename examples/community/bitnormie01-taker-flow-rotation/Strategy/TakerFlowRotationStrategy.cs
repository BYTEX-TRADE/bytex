using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace TakerFlowRotation;

/// <summary>
/// Once a week ranks the most traded perpetuals by how much of their volume came from buyers crossing the spread, holds
/// the strongest long and the weakest short with equal money on each side, and leaves the direction of the market alone.
///
/// <para>
/// Aggressive flow reaches the strategy as two daily candle series per coin, <c>COIN-BUY</c> and <c>COIN-SELL</c>, whose
/// volume is what aggressive buyers and aggressive sellers traded that day. They are ordinary candles stamped at their
/// close, so the engine decides when they can be seen and the strategy has no way to read ahead.
/// </para>
/// </summary>
public sealed class TakerFlowRotationStrategy : Strategy<TakerFlowConfig>
{
    public const string BuySuffix = "-BUY";
    public const string SellSuffix = "-SELL";

    private readonly SortedDictionary<string, Coin> _coins = new(StringComparer.Ordinal);
    private readonly Dictionary<MarketKey, (Coin Coin, bool Buying)> _flowSeries = [];

    /// <summary>The position each coin should have, in coins. What an order could not fill is made up the next day.</summary>
    private readonly SortedDictionary<string, decimal> _wanted = new(StringComparer.Ordinal);
    private Venue _venue;
    private decimal _peak;
    private bool _braking;
    private bool _stopped;

    public TakerFlowRotationStrategy(TakerFlowConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.LookbackDays, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.HistoryDays, config.LookbackDays);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.PerSide, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MinUniverse, 2 * config.PerSide);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.GrossExposure);
        ArgumentOutOfRangeException.ThrowIfNegative(config.SignalLagDays);
    }

    private sealed class Coin(string symbol, Instrument instrument, int capacity)
    {
        public string Symbol { get; } = symbol;

        public Instrument Instrument { get; } = instrument;

        public MarketKey Key => Instrument.Id;

        public FlowHistory Flow { get; } = new(capacity);
    }

    protected override void OnStart()
    {
        _venue = new Venue(Config.Venue);
        SamplingRule daily = new(1, SamplingMethod.Day, PriceType.Last);
        SamplingRule hourly = new(1, SamplingMethod.Hour, PriceType.Last);
        foreach (Instrument instrument in Cache.Instruments(_venue).OrderBy(i => i.Id.Symbol.Value, StringComparer.Ordinal))
        {
            string symbol = instrument.Id.Symbol.Value;
            if (symbol.EndsWith(BuySuffix, StringComparison.Ordinal) || symbol.EndsWith(SellSuffix, StringComparison.Ordinal))
            {
                continue;
            }

            Coin coin = new(symbol, instrument, Config.HistoryDays + Config.SignalLagDays);
            MarketKey buying = new(new Symbol(symbol + BuySuffix), _venue);
            MarketKey selling = new(new Symbol(symbol + SellSuffix), _venue);
            _coins[symbol] = coin;
            _flowSeries[buying] = (coin, true);
            _flowSeries[selling] = (coin, false);
            SubscribeBars(new CandleSeries(buying, daily));
            SubscribeBars(new CandleSeries(selling, daily));
            SubscribeBars(new CandleSeries(coin.Key, hourly));
        }

        if (_coins.Count == 0)
        {
            Log.LogError("No perpetuals found at {Venue}, so there is nothing to trade", Config.Venue);
            return;
        }

        UnixNanos midnight = Clock.Timestamp.CeilTo(UnixNanos.NanosPerDay);
        SetTimer("daily", TimeSpan.FromDays(1), midnight + Config.DecisionDelay, callback: e => OnDaily(e.EventTime));
    }

    protected override void OnBar(Bar bar)
    {
        if (_flowSeries.TryGetValue(bar.CandleSeries.MarketKey, out (Coin Coin, bool Buying) flow))
        {
            // The candle is stamped at the end of its day, so the day it describes is the one before the stamp.
            long day = (bar.EventTime.Value / UnixNanos.NanosPerDay) - 1;
            if (flow.Buying)
            {
                flow.Coin.Flow.AddBuying(day, bar.Volume.Value);
            }
            else
            {
                flow.Coin.Flow.AddSelling(day, bar.Volume.Value);
            }
        }
    }

    private void OnDaily(UnixNanos now)
    {
        if (_stopped || Equity() is not { } equity)
        {
            return;
        }

        long lastDay = (now.Value / UnixNanos.NanosPerDay) - 1;
        _peak = Math.Max(_peak, equity);
        decimal drawdown = 1m - (equity / _peak);
        if (Config.StopDrawdown > 0m && drawdown >= Config.StopDrawdown)
        {
            Log.LogWarning("Down {Drawdown} from the peak: closing everything for good", Percent(drawdown));
            _stopped = true;
            CloseAllPositionsAllInstruments();
            return;
        }

        CloseCoinsThatStoppedTrading(lastDay);
        if (now.ToDateTimeUtc().DayOfWeek == Config.RebalanceDay)
        {
            UpdateBrake(drawdown);
            Rebalance(lastDay, equity);
        }
        else
        {
            TrimOversized(equity);
            FinishTrades();
        }
    }

    private void UpdateBrake(decimal drawdown)
    {
        if (Config.BrakeDrawdown <= 0m)
        {
            return;
        }

        bool braking = _braking ? drawdown > Config.BrakeRelease : drawdown >= Config.BrakeDrawdown;
        if (braking != _braking)
        {
            Log.LogInformation("Drawdown {Drawdown}: brake {State}", Percent(drawdown), braking ? "on" : "off");
            _braking = braking;
        }
    }

    private void Rebalance(long lastDay, decimal equity)
    {
        IReadOnlyDictionary<string, decimal> targets = Targets(lastDay, equity);
        foreach (Coin coin in _coins.Values)
        {
            decimal held = Portfolio.NetPosition(coin.Key);
            decimal notional = targets.GetValueOrDefault(coin.Symbol);
            if (LastPrice(coin) is not { } price)
            {
                continue;
            }

            decimal wanted = Math.Sign(notional) * coin.Instrument.MakeQuantity(Math.Abs(notional) / price).Value;

            // A change too small to be worth an order leaves the position as it is, unless it is on its way out.
            _wanted[coin.Symbol] = wanted != 0m && Math.Abs(wanted - held) * price < Config.MinOrderNotional ? held : wanted;
        }

        FinishTrades();
    }

    /// <summary>Sends whatever is missing between the positions held and the positions wanted.</summary>
    private void FinishTrades()
    {
        List<(Coin Coin, decimal Change, bool Reduces, bool Closes)> trades = [];
        foreach ((string symbol, decimal wanted) in _wanted)
        {
            Coin coin = _coins[symbol];
            decimal held = Portfolio.NetPosition(coin.Key);
            if (held != wanted)
            {
                CancelAllOrders(coin.Key);
                trades.Add((coin, wanted - held, Math.Abs(wanted) < Math.Abs(held), wanted == 0m));
            }
        }

        // What frees money goes first, so that what needs it is never refused for want of margin.
        foreach ((Coin coin, decimal change, bool _, bool closes) in trades.OrderByDescending(t => t.Reduces))
        {
            Send(coin, change, closes);
        }
    }

    /// <summary>What to hold in each coin, in USDT: positive is long, negative is short.</summary>
    private Dictionary<string, decimal> Targets(long lastDay, decimal equity)
    {
        List<Candidate> rankable = [];
        foreach (Coin coin in _coins.Values)
        {
            if (LastPrice(coin) is not null
                && coin.Flow.AverageVolume(lastDay, Config.HistoryDays) is { } volume
                && coin.Flow.Imbalance(lastDay - Config.SignalLagDays, Config.LookbackDays) is { } score)
            {
                rankable.Add(new Candidate(coin.Symbol, volume, score));
            }
        }

        Dictionary<string, decimal> targets = new(StringComparer.Ordinal);
        IReadOnlyList<Candidate> universe = Ranking.MostTraded(rankable, Config.UniverseSize);
        if (universe.Count < Config.MinUniverse)
        {
            return targets;
        }

        if (Config.PlaceboSeed != 0)
        {
            universe = Ranking.Shuffle(universe, Config.PlaceboSeed, lastDay);
        }

        (IReadOnlyList<Candidate> longs, IReadOnlyList<Candidate> shorts) = Ranking.Split(universe, Config.PerSide);
        decimal each = equity * Config.GrossExposure / (2 * Config.PerSide) * (_braking ? 0.5m : 1m);
        decimal[] longSizes = [.. longs.Select(c => Math.Min(each, c.AverageVolume * Config.MaxVolumeShare))];
        decimal[] shortSizes = [.. shorts.Select(c => Math.Min(each, c.AverageVolume * Config.MaxVolumeShare))];

        // A side held back by the volume cap holds the other side back with it, so the two always cancel out.
        decimal side = Math.Min(longSizes.Sum(), shortSizes.Sum());
        for (int i = 0; i < longs.Count; i++)
        {
            targets[longs[i].Symbol] = longSizes[i] * side / longSizes.Sum() * Config.LongScale;
            targets[shorts[i].Symbol] = -shortSizes[i] * side / shortSizes.Sum() * Config.ShortScale;
        }

        return targets;
    }

    /// <summary>A coin with no trading on the last closed day has been halted or delisted, and is left at once.</summary>
    private void CloseCoinsThatStoppedTrading(long lastDay)
    {
        foreach (Coin coin in _coins.Values)
        {
            decimal held = Portfolio.NetPosition(coin.Key);
            if (held != 0m && !coin.Flow.Traded(lastDay))
            {
                Log.LogInformation("{Symbol} did not trade yesterday: closing", coin.Symbol);
                _wanted[coin.Symbol] = 0m;
                CancelAllOrders(coin.Key);

                // There is no next candle to wait for: this fills against the last one that traded, at the engine's
                // penalty price, which stands in for the exchange settling the contract.
                Send(coin, -held, closes: true, immediately: true);
            }
        }
    }

    /// <summary>Keeps one runaway coin, usually a short being squeezed, from becoming the whole portfolio.</summary>
    private void TrimOversized(decimal equity)
    {
        if (Config.TrimMultiple <= 0m)
        {
            return;
        }

        decimal intended = equity * Config.GrossExposure / (2 * Config.PerSide);
        foreach (Coin coin in _coins.Values)
        {
            decimal held = Portfolio.NetPosition(coin.Key);
            if (held == 0m || LastPrice(coin) is not { } price || Math.Abs(held) * price <= intended * Config.TrimMultiple)
            {
                continue;
            }

            decimal trimmed = Math.Sign(held) * coin.Instrument.MakeQuantity(intended / price).Value;
            if (Math.Abs(trimmed) < Math.Abs(_wanted.GetValueOrDefault(coin.Symbol)))
            {
                _wanted[coin.Symbol] = trimmed;
            }
        }
    }

    private void Send(Coin coin, decimal change, bool closes, bool immediately = false)
    {
        Quantity quantity = coin.Instrument.MakeQuantity(Math.Abs(change));
        if (!quantity.IsZero)
        {
            OrderSide side = change > 0m ? OrderSide.Buy : OrderSide.Sell;

            // The engine takes no plain market order for an opening. A market-to-limit order is the one that trades at
            // the opening price whatever it is, and gives up what the opening could not fill.
            SubmitOrder(immediately || Config.Execution == Execution.Market
                ? OrderFactory.Market(coin.Key, side, quantity, reduceOnly: closes)
                : OrderFactory.MarketToLimit(coin.Key, side, quantity, TimeInForce.AtTheOpen, reduceOnly: closes));
        }
    }

    private decimal? LastPrice(Coin coin) => Cache.Price(coin.Key, PriceType.Last) is { Value: > 0m } price ? price.Value : null;

    private decimal? Equity()
    {
        if (Portfolio.Account(_venue)?.BalanceTotal(Currencies.USDT) is not { } balance)
        {
            return null;
        }

        return balance.Amount + Portfolio.UnrealizedPnls(_venue).GetValueOrDefault(Currencies.USDT).Amount;
    }

    private static string Percent(decimal share) => (share * 100m).ToString("0.0", CultureInfo.InvariantCulture) + "%";
}

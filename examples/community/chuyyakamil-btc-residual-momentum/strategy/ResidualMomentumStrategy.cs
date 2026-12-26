using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Chuyyakamil.ResidualMomentum;

/// <summary>
/// Buys coins that drift up on their own, shorts coins that drift down on their own, and hedges the BTC exposure
/// of the lot. Decides once a day; checks stops and the drawdown brake on every bar.
/// </summary>
public sealed class ResidualMomentumStrategy : Strategy<ResidualMomentumConfig>
{
    private const string StateKey = "book";
    private const decimal MinOrderValue = 10m;

    private readonly Dictionary<MarketKey, Leg> _legs = [];
    private readonly Leg _btc;
    private readonly DrawdownBrake _brake;
    private UnixNanos _round;

    public ResidualMomentumStrategy(ResidualMomentumConfig config)
        : base(config)
    {
        if (config.LookbackDays is < 10 or > 365 || config.EntryT <= 0m || config.MaxDrawdown is <= 0m or >= 1m || config.Coins.Count == 0)
        {
            throw new ArgumentException("Lookback, entry, drawdown or coin list is out of range.", nameof(config));
        }

        _btc = new Leg(config.Btc);
        foreach (CandleSeries series in config.Coins)
        {
            _legs.Add(series.MarketKey, new Leg(series));
        }

        _brake = new DrawdownBrake(config.MaxDrawdown, config.PauseDays * UnixNanos.NanosPerDay);
    }

    private IEnumerable<Leg> All => _legs.Values.Append(_btc);

    protected override void OnStart()
    {
        foreach (Leg leg in All)
        {
            leg.Instrument = Cache.Instrument(leg.Series.MarketKey);
            if (leg.Instrument is null)
            {
                Log.LogError("Instrument {MarketKey} not found. Nothing will be traded.", leg.Series.MarketKey);
                return;
            }
        }

        UnixNanos from = Clock.Timestamp.Subtract(TimeSpan.FromDays(Config.LookbackDays + 2));
        foreach (Leg leg in All)
        {
            RequestBars(leg.Series, from);
            SubscribeBars(leg.Series);
        }
    }

    protected override void OnHistoricalData(IData data)
    {
        if (data is Bar bar)
        {
            Find(bar.CandleSeries.MarketKey)?.Record(bar);
        }
    }

    protected override void OnBar(Bar bar)
    {
        Find(bar.CandleSeries.MarketKey)?.Record(bar);
        if (bar.EventTime > _round)
        {
            _round = bar.EventTime;
            UnixNanos round = bar.EventTime;
            string name = "round-" + round.Value.ToString(CultureInfo.InvariantCulture);
            Clock.SetTimeAlert(name, round.Add(TimeSpan.FromSeconds(Config.SettleSeconds)), _ => OnRound(round));
        }
    }

    private Leg? Find(MarketKey key) => key == _btc.Series.MarketKey ? _btc : _legs.GetValueOrDefault(key);

    private void OnRound(UnixNanos round)
    {
        decimal equity = Equity();
        if (equity <= 0m)
        {
            return;
        }

        bool paused = _brake.Update(equity, round.Value);
        foreach (Leg leg in _legs.Values.Where(l => l.Side != 0))
        {
            if (paused || leg.LastBar < round)
            {
                leg.Side = 0;
            }
            else if (BookRules.StopHit(leg.Side, Move(leg.Close, leg.EntryPrice), Move(_btc.Close, leg.EntryBtc), leg.EntryBeta, leg.EntryVol, Config.StopSigmas))
            {
                leg.Side = 0;
                leg.Stopped = true;
            }
        }

        if (!paused && _btc.LastBar == round && Leg.EndsDay(round))
        {
            Decide(round);
        }

        Trade(equity, round);
    }

    private void Decide(UnixNanos round)
    {
        long day = Leg.DayOf(round);
        decimal[]? btc = _btc.Returns(day, Config.LookbackDays);
        if (btc is null)
        {
            return;
        }

        List<decimal> explained = [];
        foreach (Leg leg in _legs.Values)
        {
            // A coin that stopped during the day still has a close for it.
            decimal[]? own = leg.LastBar < round ? null : leg.Returns(day, Config.LookbackDays);
            CoinFit? fit = own is null ? null : MarketModel.Fit(own, btc);
            leg.Fit = own is null || Config.RemoveBtc ? fit : MarketModel.FitRaw(own);

            // The gate always reads the BTC fit, so the raw control runs in the same regime.
            if (fit is not null)
            {
                explained.Add(fit.RSquared);
            }
        }

        bool open = BookRules.GateOpen(explained, Config.MaxMeanRSquared);

        foreach (Leg leg in _legs.Values)
        {
            if (leg.Fit is not { } fit)
            {
                leg.Side = 0;
                continue;
            }

            if (Math.Abs(fit.TStat) < Config.EntryT)
            {
                leg.Stopped = false;
            }

            int side = BookRules.NextSide(leg.Side, fit.TStat, Config.EntryT, open && !leg.Stopped);
            if (side != 0 && side != leg.Side)
            {
                (leg.EntryPrice, leg.EntryBtc, leg.EntryBeta, leg.EntryVol) = (leg.Close, _btc.Close, fit.Beta, fit.ResidualVol);
            }

            leg.Side = side;
            leg.Weight = side == 0 ? 0m : BookRules.Weight(side, fit.ResidualVol, Config.TargetVol, _legs.Count, Config.MaxCoinWeight);
        }

        List<Leg> held = _legs.Values.Where(l => l.Side != 0).ToList();
        decimal hedge = BookRules.Hedge(held.Select(l => (l.Weight, l.Fit!.Beta)));
        decimal scale = BookRules.GrossScale(held.Select(l => l.Weight).Append(hedge), Config.MaxGross);
        foreach (Leg leg in held)
        {
            leg.Weight *= scale;
        }

        Log.LogInformation("Day {Day}: mean R2 {R2:F3}, {Count} coins held, hedge {Hedge:F3}", day, explained.DefaultIfEmpty().Average(), held.Count, hedge * scale);
    }

    private void Trade(decimal equity, UnixNanos round)
    {
        bool daily = Leg.EndsDay(round);
        foreach (Leg leg in _legs.Values)
        {
            if (leg.Side == 0)
            {
                leg.Weight = 0m;
                Adjust(leg, 0m, 0m);
            }
            else if (daily)
            {
                Adjust(leg, leg.Weight * equity, Math.Abs(leg.Weight) * Config.RebalanceBand * equity);
            }
        }

        if (_btc.LastBar < round)
        {
            return;
        }

        decimal hedge = Config.RemoveBtc ? BookRules.Hedge(_legs.Values.Where(l => l.Side != 0).Select(l => (l.Weight, l.Fit?.Beta ?? 0m))) : 0m;
        Adjust(_btc, hedge * equity, hedge == 0m ? 0m : Config.HedgeBand * equity);
    }

    /// <summary>Moves a leg to a target value in quote currency when it is further away than the band.</summary>
    private void Adjust(Leg leg, decimal targetValue, decimal band)
    {
        MarketKey key = leg.Series.MarketKey;
        decimal held = Portfolio.NetPosition(key);
        if (leg.Close <= 0m || (held == 0m && targetValue == 0m) || Cache.OrdersOpen(marketKey: key, strategyId: StrategyId).Count > 0)
        {
            return;
        }

        decimal target = targetValue / leg.Close;
        decimal change = target - held;
        bool closing = target == 0m;
        if (!closing && (Math.Abs(change) * leg.Close < Math.Max(band, MinOrderValue)))
        {
            return;
        }

        Quantity quantity = leg.Instrument!.MakeQuantity(Math.Abs(change));
        if (quantity.IsZero)
        {
            return;
        }

        bool reduces = held * change < 0m && Math.Abs(change) <= Math.Abs(held);

        OrderSide side = change > 0m ? OrderSide.Buy : OrderSide.Sell;

        // The engine takes AtTheOpen on market-to-limit orders only. A delisted contract has no next bar to open.
        SubmitOrder(Config.FillAtNextOpen && leg.LastBar == _round
            ? OrderFactory.MarketToLimit(key, side, quantity, TimeInForce.AtTheOpen, reduceOnly: reduces)
            : OrderFactory.Market(key, side, quantity, reduceOnly: reduces));
    }

    private decimal Equity()
    {
        Venue venue = _btc.Series.MarketKey.Venue;
        Currency currency = _btc.Instrument!.SettlementCurrency;
        decimal balance = Portfolio.Account(venue)?.BalanceTotal(currency)?.Amount ?? 0m;
        return balance + (Portfolio.UnrealizedPnls(venue).TryGetValue(currency, out Money open) ? open.Amount : 0m);
    }

    private static decimal Move(decimal now, decimal then) => then == 0m ? 0m : (now / then) - 1m;

    // OnStop closes the book, so sides start flat after a restart. The brake and the stopped coins carry over.
    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        [StateKey] = JsonSerializer.SerializeToUtf8Bytes(new SavedBook(
            _brake.Peak,
            _brake.PausedUntil,
            _legs.Where(l => l.Value.Stopped).Select(l => l.Key.ToString()).ToArray())),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue(StateKey, out byte[]? bytes) || JsonSerializer.Deserialize<SavedBook>(bytes) is not { } book)
        {
            return;
        }

        _brake.Restore(book.Peak, book.PausedUntil);
        foreach ((MarketKey key, Leg leg) in _legs)
        {
            leg.Stopped = book.Stopped.Contains(key.ToString());
        }
    }

    protected override void OnStop()
    {
        if (_btc.Instrument is null)
        {
            return;
        }

        foreach (Leg leg in All)
        {
            CancelAllOrders(leg.Series.MarketKey);
            CloseAllPositions(leg.Series.MarketKey);
        }
    }

    private sealed record SavedBook(decimal Peak, long PausedUntil, string[] Stopped);
}

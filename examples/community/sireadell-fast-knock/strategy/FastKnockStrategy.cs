using System.Globalization;
using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Sireadell.FastKnock;

/// <summary>
/// A weekly ladder of buy orders that times its own fills. Each step has a deadline from the first passage formula of
/// a price with no trend. A step reached sooner than that market would in 19 cases of 20 cancels every order below.
/// </summary>
/// <remarks>
/// Fills are only written down when they arrive. Every decision is taken at a candle's close, because an order pulled
/// in the middle of the candle that filled the one above could not have been pulled by anybody reading closed candles.
/// A cash account locks coins under a resting sale, so the stop is cancelled first, the sale is sent once that is
/// confirmed, and the stop is then placed again for the rest.
/// </remarks>
public sealed class FastKnockStrategy : Strategy<FastKnockConfig>
{
    private const long HourNanos = KnockRule.HourNanos;

    private readonly Dictionary<MarketKey, Ladder> _ladders = [];
    private readonly Dictionary<ClientOrderId, (Ladder Ladder, int Rung)> _buys = [];
    private decimal _best;
    private long _brakeUntil;
    private long _brakeChecked;

    public FastKnockStrategy(FastKnockConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Require(config.CandleSeries.Count > 0, nameof(config.CandleSeries), "at least one series");
        Require(config.Rungs.Count > 0 && config.Rungs[0] > 0m && config.Rungs.Zip(config.Rungs.Skip(1)).All(p => p.Second > p.First), nameof(config.Rungs), "distances above 0, nearest first");
        Require(config.StopAt > config.Rungs[^1], nameof(config.StopAt), "under the last step");
        Require(config.Critical > 0m, nameof(config.Critical), "above 0");
        Require(config.LadderHours is > 0 and < 168, nameof(config.LadderHours), "between 0 and 168");
        Require(config.HoldHours > 0, nameof(config.HoldHours), "above 0");
        Require(config.SigmaNeeded > 0 && config.SigmaNeeded <= config.SigmaHours, nameof(config.SigmaNeeded), "between 1 and the window");
        Require(config.RiskFraction is > 0m and < 1m, nameof(config.RiskFraction), "a share of equity between 0 and 1");
        Require(config.MaxExposure > 0m && config.MaxExposure * config.CandleSeries.Count <= 0.95m, nameof(config.MaxExposure), "above 0 and at most 0.95 over all coins together");
        Require(config.AccountBrake is > 0m and < 1m, nameof(config.AccountBrake), "between 0 and 1");
        Require(config.PullChance is >= 0m and <= 1m, nameof(config.PullChance), "a chance from 0 to 1");
    }

    protected override void OnStart()
    {
        foreach (CandleSeries series in Config.CandleSeries)
        {
            if (Cache.Instrument(series.MarketKey) is not { } instrument)
            {
                Log.LogError("Instrument {MarketKey} not found. It will not be traded.", series.MarketKey);
                continue;
            }

            _ladders.TryAdd(series.MarketKey, new Ladder(instrument, Config.Rungs.Count));
            SubscribeBars(series);
        }
    }

    protected override void OnBar(Bar bar)
    {
        if (!_ladders.TryGetValue(bar.CandleSeries.MarketKey, out Ladder? ladder))
        {
            return;
        }

        long now = bar.EventTime.Value;
        ladder.Now = now;
        ladder.LastClose = bar.Close.Value;
        if (now % HourNanos == 0)
        {
            ladder.Hours.Add((now, bar.Close.Value));
            if (ladder.Hours.Count > 2 * Config.SigmaHours)
            {
                ladder.Hours.RemoveRange(0, ladder.Hours.Count - Config.SigmaHours - 1);
            }
        }

        HandleKnocks(ladder, now);
        if (ladder.Held > 0m)
        {
            Protect(ladder, now);
        }

        Lay(ladder, now);
    }

    /// <summary>Times the steps filled since the last candle, nearest first, and pulls what is below if the rule says so.</summary>
    private void HandleKnocks(Ladder ladder, long now)
    {
        bool pull = false;
        long before = ladder.Start;
        decimal at = 0m;
        for (int k = 0; k < ladder.Rungs.Length; k++)
        {
            Rung rung = ladder.Rungs[k];
            if (rung is { Filled: true, At: 0 })
            {
                rung.At = now;
                decimal gap = Config.Rungs[k] - at;
                long elapsed = now - before;
                bool fast = KnockRule.IsFast(elapsed, gap, Config.Critical);
                pull |= Config.Mode switch
                {
                    PullMode.FastKnock => fast,
                    PullMode.PullSlow => !fast,
                    PullMode.PullRandom => KnockRule.Draw(Config.Seed, ladder.Coin, ladder.Start, k) < Config.PullChance,
                    _ => false,
                };
                Log.LogInformation("{Coin} ladder {Start} step {Step} at {Now}: {Minutes} minutes, {Speed}", ladder.Coin, ladder.Start, k + 1, now, elapsed / 60_000_000_000L, fast ? "fast" : "slow");
            }

            if (rung.At != 0)
            {
                before = rung.At;
                at = Config.Rungs[k];
            }
        }

        if (pull && !ladder.Pulled)
        {
            ladder.Pulled = true;
            CancelBuys(ladder);
        }
    }

    /// <summary>Sells what is due and keeps one stop for the rest.</summary>
    private void Protect(Ladder ladder, long now)
    {
        if (ladder.LastClose <= ladder.Stop)
        {
            ladder.Stopped = true;
        }

        if (ladder.Stopped)
        {
            CancelBuys(ladder);
        }

        if (ladder.Sale is { IsClosed: false } late)
        {
            CancelOrder(late);
        }

        decimal due = Due(ladder, now);
        decimal keep = ladder.Held - due;
        if (due == 0m && ladder.StopOrder is { IsClosed: false } same && same.Quantity.Value - same.FilledQuantity.Value == keep)
        {
            return;
        }

        if (ladder.StopOrder is { IsClosed: false } stop)
        {
            CancelOrder(stop);
            if (!stop.IsClosed)
            {
                ladder.Waiting = true;
                return;
            }
        }

        Place(ladder, now);
    }

    private void Place(Ladder ladder, long now)
    {
        ladder.Waiting = false;
        Instrument instrument = ladder.Instrument;
        decimal due = Due(ladder, now);
        decimal keep = ladder.Held - due;
        if (due > 0m)
        {
            ladder.Sale = OrderFactory.MarketToLimit(instrument.Id, OrderSide.Sell, instrument.MakeQuantity(due), TimeInForce.AtTheOpen, tags: [ladder.Stopped ? "stopped" : "time"]);
            SubmitOrder(ladder.Sale);
        }

        if (keep > 0m)
        {
            ladder.StopOrder = OrderFactory.StopMarket(instrument.Id, OrderSide.Sell, instrument.MakeQuantity(keep), instrument.MakePrice(ladder.Stop), tags: ["stop"]);
            SubmitOrder(ladder.StopOrder);
        }
    }

    private decimal Due(Ladder ladder, long now) =>
        ladder.Stopped ? ladder.Held : ladder.Rungs.Where(r => IsDue(r, now)).Sum(r => r.Held);

    private bool IsDue(Rung rung, long now) => rung.At != 0 && now >= rung.At + (Config.HoldHours * HourNanos);

    /// <summary>A new ladder at Monday 00:00 UTC, or at the first candle up to 01:00 that finds the coin flat.</summary>
    private void Lay(Ladder ladder, long now)
    {
        // The Unix epoch was a Thursday; Monday 5 January 1970 is four days later.
        long monday = now - ((now - (96 * HourNanos)) % KnockRule.WeekNanos);
        if (now - monday > HourNanos || ladder.Week == monday)
        {
            return;
        }

        CheckBrake(monday);
        if (ladder.Held > 0m || ladder.Rungs.Any(r => r.Buy is { IsClosed: false }))
        {
            return;
        }

        ladder.Week = monday;
        ladder.Clear();
        if (now < _brakeUntil || KnockRule.WeeklyMove(ladder.Hours, now, Config.SigmaHours, Config.SigmaNeeded) is not { } sigma)
        {
            return;
        }

        Instrument instrument = ladder.Instrument;
        decimal tick = instrument.PriceIncrement.Value;
        decimal start = ladder.LastClose;
        decimal stop = KnockRule.Down(start * (1m - (Config.StopAt * sigma)), tick);
        if (stop <= 0m)
        {
            return;
        }

        decimal[] prices = [.. Config.Rungs.Select(r => KnockRule.Down(start * (1m - (r * sigma)), tick))];
        decimal mean = prices.Average();
        decimal equity = Equity();
        decimal total = Math.Min(Config.RiskFraction * equity / (mean - stop), Config.MaxExposure * equity / mean);
        decimal lot = KnockRule.Down(total / prices.Length, instrument.SizeIncrement.Value);
        if (lot <= 0m || (instrument.MinQuantity is { } min && lot < min.Value))
        {
            return;
        }

        ladder.Start = now;
        ladder.Stop = stop;
        ladder.Stopped = false;
        ladder.Pulled = false;
        ladder.StopOrder = null;
        ladder.Sale = null;
        UnixNanos end = new(now + (Config.LadderHours * HourNanos));
        for (int k = 0; k < prices.Length; k++)
        {
            Order buy = OrderFactory.Limit(instrument.Id, OrderSide.Buy, instrument.MakeQuantity(lot), instrument.MakePrice(prices[k]), TimeInForce.Gtd, end, postOnly: true, tags: [FormattableString.Invariant($"step-{k + 1}")]);
            ladder.Rungs[k].Buy = buy;
            _buys[buy.ClientOrderId] = (ladder, k);
            SubmitOrder(buy);
        }
    }

    /// <summary>Once each Monday: equity 10 % under its best stops new ladders for four weeks, and the best starts again.</summary>
    private void CheckBrake(long monday)
    {
        if (_brakeChecked == monday)
        {
            return;
        }

        _brakeChecked = monday;
        decimal equity = Equity();
        if (equity <= _best * (1m - Config.AccountBrake))
        {
            _brakeUntil = monday + (Config.BrakeWeeks * KnockRule.WeekNanos);
            _best = equity;
            Log.LogInformation("Account brake: no new ladders for {Weeks} weeks from {Monday}.", Config.BrakeWeeks, monday);
        }

        _best = Math.Max(_best, equity);
    }

    private decimal Equity()
    {
        Instrument any = _ladders.Values.First().Instrument;
        decimal cash = Portfolio.Account(any.Id.Venue)?.BalanceTotal(any.QuoteCurrency)?.Amount ?? 0m;
        return cash + _ladders.Values.Sum(l => l.Held * l.LastClose);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        decimal quantity = e.LastQty.Value;
        if (_buys.TryGetValue(e.ClientOrderId, out (Ladder Ladder, int Rung) buy))
        {
            Rung rung = buy.Ladder.Rungs[buy.Rung];
            rung.Held += quantity;
            rung.Filled = true;
            return;
        }

        if (!_ladders.TryGetValue(e.MarketKey, out Ladder? ladder))
        {
            return;
        }

        long now = ladder.Now;
        if (ladder.StopOrder?.ClientOrderId == e.ClientOrderId)
        {
            ladder.Stopped = true;
            ladder.Take(quantity, r => !IsDue(r, now));
        }
        else if (ladder.Sale?.ClientOrderId == e.ClientOrderId)
        {
            ladder.Take(quantity, r => IsDue(r, now));
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_ladders.TryGetValue(e.MarketKey, out Ladder? ladder) && ladder.Waiting && ladder.StopOrder?.ClientOrderId == e.ClientOrderId)
        {
            // The venue frees the coins just after it reports the cancel, so the sale goes out a second later.
            Clock.SetTimeAlert(
                $"{AlertName(ladder)}", Clock.Timestamp.AddNanos(1_000_000_000L),
                _ =>
                {
                    if (ladder.Waiting && ladder.Held > 0m)
                    {
                        Place(ladder, ladder.Now);
                    }
                });
        }
    }

    private string AlertName(Ladder ladder) => $"{StrategyId}-{ladder.Coin}-place";

    protected override void OnStop()
    {
        // A stopped strategy buys nothing more. Its stops stay, so no lot is left bare.
        foreach (Ladder ladder in _ladders.Values)
        {
            CancelBuys(ladder);
        }
    }

    private void CancelBuys(Ladder ladder)
    {
        foreach (Rung rung in ladder.Rungs)
        {
            if (rung.Buy is { IsClosed: false } buy)
            {
                CancelOrder(buy);
            }
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        Dictionary<string, byte[]> state = new(StringComparer.Ordinal)
        {
            ["account"] = Bytes(string.Join(';', Ladder.Text(_best), _brakeUntil, _brakeChecked)),
        };
        foreach ((MarketKey key, Ladder l) in _ladders)
        {
            List<string> fields =
            [
                Ladder.Text(l.LastClose), Whole(l.Week), Whole(l.Start), Ladder.Text(l.Stop), l.Stopped ? "1" : "0", l.Pulled ? "1" : "0",
                l.StopOrder?.ClientOrderId.Value ?? "", l.Sale?.ClientOrderId.Value ?? "",
            ];
            foreach (Rung r in l.Rungs)
            {
                fields.AddRange([r.Buy?.ClientOrderId.Value ?? "", Ladder.Text(r.Held), Whole(r.At), r.Filled ? "1" : "0"]);
            }

            state[$"ladder:{key}"] = Bytes(string.Join(';', fields));
            state[$"hours:{key}"] = Bytes(string.Join(';', l.Hours.Select(h => $"{Whole(h.At)},{Ladder.Text(h.Close)}")));
        }

        return state;
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.TryGetValue("account", out byte[]? account))
        {
            string[] f = Fields(account);
            _best = Ladder.Number(f[0]);
            _brakeUntil = Whole(f[1]);
            _brakeChecked = Whole(f[2]);
        }

        foreach (CandleSeries series in Config.CandleSeries)
        {
            MarketKey key = series.MarketKey;
            if (Cache.Instrument(key) is not { } instrument || !state.TryGetValue($"ladder:{key}", out byte[]? saved))
            {
                continue;
            }

            Ladder l = new(instrument, Config.Rungs.Count);
            string[] f = Fields(saved);
            l.LastClose = Ladder.Number(f[0]);
            l.Week = Whole(f[1]);
            l.Start = Whole(f[2]);
            l.Stop = Ladder.Number(f[3]);
            l.Stopped = f[4] == "1";
            l.Pulled = f[5] == "1";
            l.StopOrder = Find(f[6]);
            l.Sale = Find(f[7]);
            for (int k = 0; k < l.Rungs.Length; k++)
            {
                int at = 8 + (4 * k);
                Rung rung = l.Rungs[k];
                rung.Buy = Find(f[at]);
                rung.Held = Ladder.Number(f[at + 1]);
                rung.At = Whole(f[at + 2]);
                rung.Filled = f[at + 3] == "1";
                if (rung.Buy is { } buy)
                {
                    _buys[buy.ClientOrderId] = (l, k);
                }
            }

            if (state.TryGetValue($"hours:{key}", out byte[]? hours))
            {
                l.Hours.AddRange(Fields(hours).Where(h => h.Length > 0).Select(h => h.Split(',')).Select(h => (Whole(h[0]), Ladder.Number(h[1]))));
            }

            _ladders[key] = l;
        }
    }

    private Order? Find(string id) => id.Length == 0 ? null : Cache.Order(new ClientOrderId(id));

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static string[] Fields(byte[] bytes) => Encoding.UTF8.GetString(bytes).Split(';');

    private static string Whole(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static long Whole(string text) => long.Parse(text, CultureInfo.InvariantCulture);

    private static void Require(bool holds, string name, string range)
    {
        if (!holds)
        {
            throw new ArgumentOutOfRangeException(name, $"{name} must be {range}.");
        }
    }
}

using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace SegregatedCarry;

public sealed partial class SegregatedCarryStrategy
{
    private decimal?[] _excursionCvar = [];

    /// <summary>What one dispatch sees: balances, positions (spot long and perp short as positive numbers), equity.</summary>
    private sealed class Tick
    {
        public required long Stamp { get; init; }
        public required decimal[] SpotQty { get; init; }
        public required decimal[] PerpQty { get; init; }
        public required decimal[] Target { get; init; }
        public required bool[] Locked { get; init; }
        public required bool[] Fresh { get; init; }
        public decimal Equity { get; set; }

        /// <summary>USDT set aside this instant by spot buys not yet filled.</summary>
        public decimal SpotReserved { get; set; }
    }

    private Tick Observe(long stamp)
    {
        int n = Config.Assets.Count;
        var tick = new Tick
        {
            Stamp = stamp,
            SpotQty = new decimal[n],
            PerpQty = new decimal[n],
            Target = new decimal[n],
            Locked = new bool[n],
            Fresh = new bool[n],
        };
        for (int i = 0; i < n; i++)
        {
            AssetState a = _state.Assets[i];
            tick.SpotQty[i] = Held(Config.Assets[i].Spot);
            tick.PerpQty[i] = -Held(Config.Assets[i].Perp);
            tick.Target[i] = Math.Min(tick.SpotQty[i], tick.PerpQty[i]);
            tick.Fresh[i] = a.SpotTime == stamp && a.PerpTime == stamp;
            a.Working.RemoveAll(id => Cache.Order(new ClientOrderId(id)) is not { IsClosed: false });
            tick.Locked[i] = a.Working.Count > 0;
            Measure(a, stamp, Math.Abs(tick.SpotQty[i] - tick.PerpQty[i]));
        }

        tick.Equity = Equity(tick);
        if (HeldLegsTraded(tick))
        {
            _state.Peak = Math.Max(_state.Peak, tick.Equity);
        }
        return tick;
    }

    /// <summary>
    /// True when flat, or when every held leg has a bar at this stamp with volume. This covers zero-volume and
    /// missing bars only, not a bar that traded and then stopped mid-hour.
    /// </summary>
    private bool HeldLegsTraded(Tick tick) => _state.Assets.Select((a, i) =>
        (tick.SpotQty[i] == 0m || (a.SpotTime == tick.Stamp && a.SpotTraded))
        && (tick.PerpQty[i] == 0m || (a.PerpTime == tick.Stamp && a.PerpTraded))).All(ok => ok);

    private static void Measure(AssetState a, long stamp, decimal unmatched)
    {
        if (a.UnmatchedSince != 0)
        {
            a.UnmatchedMaxHours = Math.Max(a.UnmatchedMaxHours, (stamp - a.UnmatchedSince) / (decimal)Hour);
        }

        a.UnmatchedSince = unmatched == 0m ? 0 : a.UnmatchedSince == 0 ? stamp : a.UnmatchedSince;
        a.UnmatchedMaxQuantity = Math.Max(a.UnmatchedMaxQuantity, unmatched);
    }

    private decimal Held(MarketKey key) => Cache.PositionsOpen(marketKey: key, strategyId: StrategyId).Sum(p => p.SignedQuantity);

    private decimal Cash(string venue) => Cache.AccountForVenue(new Venue(venue))?.BalanceTotal(Currencies.USDT)?.Amount ?? 0m;

    private decimal Free(string venue) => Cache.AccountForVenue(new Venue(venue))?.BalanceFree(Currencies.USDT)?.Amount ?? 0m;

    private decimal Unrealized(MarketKey key, decimal mark) =>
        Cache.PositionsOpen(marketKey: key, strategyId: StrategyId).Sum(p => p.SignedQuantity * (mark - p.AvgPxOpen));

    private string SpotVenue => Config.Assets[0].Spot.Venue.Value;

    private string PerpVenue => Config.Assets[0].Perp.Venue.Value;

    /// <summary>Spot cash plus coins at the last close (segregated only).</summary>
    private decimal SpotWallet(Tick tick) =>
        Cash(SpotVenue) + Enumerable.Range(0, Config.Assets.Count).Sum(i => tick.SpotQty[i] * _state.Assets[i].SpotClose);

    private decimal PerpUnrealized() =>
        Enumerable.Range(0, Config.Assets.Count).Sum(i => Unrealized(Config.Assets[i].Perp, _state.Assets[i].PerpClose));

    private decimal Bridge() => Config.Unified || Config.BridgeVenue.Length == 0 ? 0m : Cash(Config.BridgeVenue);

    /// <summary>Unified: spot is margined, not paid for, so its unrealised PnL is added to the balance, not its value.</summary>
    private decimal Equity(Tick tick) => Config.Unified
        ? Cash(PerpVenue) + PerpUnrealized() + Enumerable.Range(0, Config.Assets.Count).Sum(i => Unrealized(Config.Assets[i].Spot, _state.Assets[i].SpotClose))
        : SpotWallet(tick) + Cash(PerpVenue) + PerpUnrealized() + Bridge();

    private decimal FundingSum(AssetState a, long from, long to) => a.Funding.Where(f => f.T > from && f.T <= to).Sum(f => f.V);

    private decimal Phi(AssetState a) =>
        FundingSum(a, Now - (Config.LookbackDays * Day), Now) / Config.LookbackDays;

    private long Now => Clock.Timestamp.Value;

    /// <summary>8h sampling of 1-day hedged returns and h-day upside excursions; nothing is ever filled in.</summary>
    private void Sample(long stamp)
    {
        long oldest = stamp - (Config.RiskWindowDays * Day);
        for (int i = 0; i < Config.Assets.Count; i++)
        {
            AssetState a = _state.Assets[i];
            foreach (Excursion e in a.Pending.Where(e => stamp >= e.T + (Config.ExcursionDays * Day)).ToList())
            {
                if (e.High > 0m)
                {
                    a.Excursions.Add(new Point { T = e.T, V = (e.High / e.Close) - 1m });
                }

                a.Pending.Remove(e);
            }

            if (a.PerpTime == stamp)
            {
                a.Pending.Add(new Excursion { T = stamp, Close = a.PerpClose });
            }

            if (a.SpotTime == stamp && a.PerpTime == stamp)
            {
                if (a.Marks.Find(m => m.T == stamp - Day) is { } prior)
                {
                    decimal hedged = ((a.SpotClose - prior.Spot - (a.PerpClose - prior.Perp)) / prior.Spot) + FundingSum(a, Now - Day, Now);
                    a.Returns.Add(new Point { T = stamp, V = hedged });
                }

                a.Marks.Add(new Mark { T = stamp, Spot = a.SpotClose, Perp = a.PerpClose });
            }

            a.Marks.RemoveAll(m => m.T < stamp - Day);
            a.Returns.RemoveAll(r => r.T <= oldest);
            a.Excursions.RemoveAll(r => r.T <= oldest);
            a.Funding.RemoveAll(f => f.T <= stamp - ((Config.LookbackDays + 1) * Day));
        }

        _excursionCvar = [];
    }

    /// <summary>CVaR99 of the upside excursion, null while no sample is complete.</summary>
    private decimal? ExcursionCvar(int i)
    {
        if (_excursionCvar.Length != Config.Assets.Count)
        {
            _excursionCvar = _state.Assets
                .Select(a => a.Excursions.Count == 0 ? (decimal?)null : Math.Max(0m, TailStatistics.ExpectedShortfall(TailStatistics.Sorted(a.Excursions.Select(e => e.V)), 0.99m)))
                .ToArray();
        }

        return _excursionCvar[i];
    }

    /// <summary>Ascending losses of the book {asset: notional} over the joint past days where every asset has a sample.</summary>
    private decimal[] Losses(IReadOnlyList<(int Asset, decimal Notional)> book)
    {
        if (book.Count == 0)
        {
            return [];
        }

        var joint = _state.Assets[book[0].Asset].Returns.ToDictionary(r => r.T, r => -book[0].Notional * r.V);
        foreach (var (asset, notional) in book.Skip(1))
        {
            var mine = _state.Assets[asset].Returns.ToDictionary(r => r.T, r => r.V);
            foreach (long t in joint.Keys.ToList())
            {
                if (mine.TryGetValue(t, out decimal v))
                {
                    joint[t] -= notional * v;
                }
                else
                {
                    joint.Remove(t);
                }
            }
        }

        return TailStatistics.Sorted(joint.Values);
    }
}

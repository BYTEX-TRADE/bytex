using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace SegregatedCarry;

/// <summary>
/// Spot long / perpetual short funding carry. On each bar stamp T an alert at T+1s runs, in order: samples, missing
/// bar cancels, leg reconciliation, flatten, LaR trim, 8h decisions, then at 00:00 transfers and the risk log.
/// </summary>
public sealed partial class SegregatedCarryStrategy : Strategy<SegregatedCarryConfig>
{
    private const long Hour = 3_600_000_000_000L;
    private const long Day = 24 * Hour;

    private CarryState _state = new();
    private Instrument[] _spot = [];
    private Instrument[] _perp = [];

    public SegregatedCarryStrategy(SegregatedCarryConfig config)
        : base(config)
    {
        config.Validate();
        _state.Assets = config.Assets.Select(_ => new AssetState()).ToList();
    }

    /// <summary>Test seam: from this stamp on, every dispatch is preceded by a save / wipe / load round trip.</summary>
    internal UnixNanos? RestartFrom { get; set; }

    internal IReadOnlyList<string> Events => _state.EventRows;
    internal IReadOnlyList<string> RiskRows => _state.RiskRows;
    internal CarryState Memory => _state;

    protected override void OnStart()
    {
        _spot = Config.Assets.Select(a => Cache.Instrument(a.Spot) ?? throw new InvalidOperationException($"no instrument {a.Spot.Value}")).ToArray();
        _perp = Config.Assets.Select(a => Cache.Instrument(a.Perp) ?? throw new InvalidOperationException($"no instrument {a.Perp.Value}")).ToArray();
        List<CashLeg> legs = TransferChannel.Legs(Config.Channel);
        legs.Clear();
        legs.AddRange(_state.Legs);
        foreach (AssetConfig asset in Config.Assets)
        {
            SubscribeBars(Series(asset.Spot));
            SubscribeBars(Series(asset.Perp));
            SubscribeFundingRates(asset.Signal);
        }

        // Restored transfers in flight: the venue modules need a clock instant at the landing time.
        foreach (long due in legs.Where(l => !l.Done && l.Due > Clock.Timestamp.Value).Select(l => l.Due).Distinct())
        {
            SetTimeAlert(Invariant($"arrival:{due}"), new UnixNanos(due), _ => { });
        }
    }

    private static CandleSeries Series(MarketKey key) => new(key, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        for (int i = 0; i < Config.Assets.Count; i++)
        {
            if (Config.Assets[i].Signal == update.MarketKey)
            {
                _state.Assets[i].Funding.Add(new Point { T = update.EventTime.Value, V = update.Rate });
            }
        }
    }

    protected override void OnBar(Bar bar)
    {
        long t = bar.EventTime.Value;
        for (int i = 0; i < Config.Assets.Count; i++)
        {
            AssetState a = _state.Assets[i];
            if (Config.Assets[i].Spot == bar.CandleSeries.MarketKey)
            {
                a.SpotTime = t;
                a.SpotClose = bar.Close.Value;
                a.SpotTraded = bar.Volume.Value > 0m;
            }
            else if (Config.Assets[i].Perp == bar.CandleSeries.MarketKey)
            {
                a.PerpTime = t;
                a.PerpClose = bar.Close.Value;
                a.PerpTraded = bar.Volume.Value > 0m;
                foreach (Excursion e in a.Pending)
                {
                    if (t > e.T && t <= e.T + (Config.ExcursionDays * Day))
                    {
                        e.High = Math.Max(e.High, bar.High.Value);
                    }
                }
            }
        }

        if (t > _state.Stamp)
        {
            _state.Stamp = t;
            if (_state.FirstStamp == 0)
            {
                _state.FirstStamp = t;
            }

            SetTimeAlert("dispatch", bar.EventTime.Add(TimeSpan.FromSeconds(1)), _ => Dispatch());
        }
    }

    private void Dispatch()
    {
        if (RestartFrom is { } from && _state.Stamp >= from.Value)
        {
            IDictionary<string, byte[]> saved = OnSave();
            _state = new CarryState();
            OnLoad(saved);
        }

        long stamp = _state.Stamp;
        int hour = (int)(stamp / Hour % 24);
        if (hour % 8 == 0)
        {
            Sample(stamp);
        }

        Tick tick = Observe(stamp);
        LandTransfers();
        CancelOnMissingBar(tick);
        Reconcile(tick);

        bool trading = stamp >= _state.FirstStamp - Hour + (Config.MinHistoryDays * Day) && (Config.Start is not { } start || stamp >= start.Value);
        bool flattening = Config.End is { } end && stamp >= end.Value;
        if (flattening)
        {
            Flatten(tick);
        }
        else
        {
            if (Config.Lar)
            {
                TrimForLiquidity(tick);
            }

            if (trading && hour % 8 == 0)
            {
                Decide(tick);
            }
        }

        if (trading && hour == 0)
        {
            if (!Config.Unified && !flattening)
            {
                RequestTransfer(tick);
            }

            LogRisk(tick);
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        _state.Legs = TransferChannel.Legs(Config.Channel).ToList();
        return new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["carry"] = JsonSerializer.SerializeToUtf8Bytes(_state) };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (state.TryGetValue("carry", out byte[]? bytes))
        {
            _state = JsonSerializer.Deserialize<CarryState>(bytes) ?? throw new InvalidOperationException("empty state");
            if (_state.Assets.Count != Config.Assets.Count)
            {
                throw new InvalidOperationException("saved state does not match the configured assets.");
            }

            List<CashLeg> legs = TransferChannel.Legs(Config.Channel);
            legs.Clear();
            legs.AddRange(_state.Legs);
        }
    }

    protected override void OnStop() => WriteTelemetry();
}

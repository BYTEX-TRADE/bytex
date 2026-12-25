using System.Text;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Newgodev.Strategies.CrossVenueFundingArb;

internal enum PendingPairAction
{
    None = 0,
    Entering = 1,
    Exiting = 2,
}

/// <summary>
/// Institutional Dual-Venue Perpetual Funding-Spread &amp; Basis-Convergence Arbitrage Strategy.
/// Operates simultaneously across two siloed margin venues (Venue A: BINANCE USD-M Perpetual,
/// Venue B: OKX Perpetual Swap) on 12 pre-2022 major pairs:
///   - 100% pure-decimal arithmetic (zero IEEE-754 binary floating-point operations)
///   - Timestamp-synchronized multi-venue 4h bar barrier (skips revised bars, stream-order invariant)
///   - 8-hour bucket synchronized funding-spread dual EWMA (absorbs +1..15ms venue timestamp jitter)
///   - Cross-venue basis convergence filter &amp; fee-amortized expected net edge slot rotation (top K active pairs)
///   - Exact common-step (decimal LCM) base-unit delta matching (qA + qB == 0)
///   - 2-stage passive PostOnly maker execution + 1-bar atomic Market delta-repair (bounded &lt;= 1 bar naked risk)
///   - Siloed dual-venue margin-health guard preventing single-venue liquidation without inter-venue transfers
///   - Smooth portfolio drawdown hysteresis brake and full OnSave/OnLoad/OnReset persistence.
/// </summary>
public sealed class CrossVenueFundingArbStrategy : Strategy<CrossVenueFundingArbConfig>
{
    private const string StateKey = "cross_venue_funding_arb_state_v1";

    private sealed class LegState
    {
        public required MarketKey MarketKey { get; init; }

        public required CandleSeries CandleSeries { get; init; }

        public required bool IsVenueA { get; init; }

        public Instrument? Instrument { get; set; }

        public decimal LastClose { get; set; }

        public ClientOrderId? ActiveOrderId { get; set; }
    }

    private sealed class PairState
    {
        public required CrossVenuePairConfig PairConfig { get; init; }

        public required LegState VenueA { get; init; }

        public required LegState VenueB { get; init; }

        public List<decimal> BasisHistory { get; } = new();

        public Dictionary<long, decimal> PendingBucketA { get; } = new();

        public Dictionary<long, decimal> PendingBucketB { get; } = new();

        public long LastSyncedFundingBucket { get; set; }

        public decimal? FastSpreadEma { get; set; }

        public decimal? SlowSpreadEma { get; set; }

        public decimal LastSpread8h { get; set; }

        public int FundingBucketCount { get; set; }

        public bool IsOpen { get; set; }

        public int Direction { get; set; }

        public PendingPairAction PendingAction { get; set; }

        public decimal EntryAlignedBasis { get; set; }

        public int BarsHeld { get; set; }

        public int ConsecutiveDecayBars { get; set; }

        public int CooldownBarsRemaining { get; set; }

        public decimal LastRawBasis { get; set; }

        public decimal LastExpectedNetEdge { get; set; }
    }

    private readonly record struct VenueSnapshot(
        decimal Equity,
        decimal FreeQuote,
        decimal TotalNotional,
        Dictionary<string, decimal> PairUnrealizedPnl,
        Dictionary<string, decimal> PairNotional);

    private sealed class PersistedState
    {
        public decimal HighWaterMark { get; set; }

        public bool DrawdownBrakeLatched { get; set; }

        public int BarStepsElapsed { get; set; }

        public int DeltaRepairCount { get; set; }

        public int MarginDeriskCount { get; set; }

        public Dictionary<string, PersistedLegState> Legs { get; set; } = new(StringComparer.Ordinal);

        public Dictionary<string, PersistedPairState> Pairs { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class PersistedLegState
    {
        public decimal LastClose { get; set; }

        public string? ActiveOrderId { get; set; }
    }

    private sealed class PersistedPairState
    {
        public List<decimal> BasisHistory { get; set; } = new();

        public Dictionary<string, decimal> PendingBucketA { get; set; } = new(StringComparer.Ordinal);

        public Dictionary<string, decimal> PendingBucketB { get; set; } = new(StringComparer.Ordinal);

        public long LastSyncedFundingBucket { get; set; }

        public decimal? FastSpreadEma { get; set; }

        public decimal? SlowSpreadEma { get; set; }

        public decimal LastSpread8h { get; set; }

        public int FundingBucketCount { get; set; }

        public bool IsOpen { get; set; }

        public int Direction { get; set; }

        public int PendingAction { get; set; }

        public decimal EntryAlignedBasis { get; set; }

        public int BarsHeld { get; set; }

        public int ConsecutiveDecayBars { get; set; }

        public int CooldownBarsRemaining { get; set; }

        public decimal LastRawBasis { get; set; }

        public decimal LastExpectedNetEdge { get; set; }
    }

    private readonly Dictionary<MarketKey, LegState> _legs = new();
    private readonly Dictionary<MarketKey, (PairState Pair, bool IsVenueA)> _fundingLookup = new();
    private readonly List<MarketKey> _orderedKeys = new();
    private readonly List<PairState> _pairs = new();
    private readonly HashSet<MarketKey> _seenAtCurrentTimestamp = new();
    private readonly Currency _settlementCurrency;
    private UnixNanos _pendingTimestamp;
    private decimal _highWaterMark;
    private bool _drawdownBrakeLatched;
    private int _barStepsElapsed;
    private int _deltaRepairCount;
    private int _deltaCompleteCount;
    private int _orphanFlattenCount;
    private int _exitSweepCount;
    private int _marginDeriskCount;

    public CrossVenueFundingArbStrategy(CrossVenueFundingArbConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.VenueA == config.VenueB)
        {
            throw new ArgumentException("VenueA and VenueB must be distinct exchanges for cross-venue arbitrage.", nameof(config));
        }

        if (config.Pairs is null || config.Pairs.Count == 0)
        {
            throw new ArgumentException("At least one dual-venue perpetual pair must be configured.", nameof(config));
        }

        if (config.FastSpreadEmaPeriod < 1 || config.SlowSpreadEmaPeriod < config.FastSpreadEmaPeriod || config.MinFundingBuckets < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Funding EMA periods must satisfy 1 <= Fast <= Slow and MinFundingBuckets >= 1.");
        }

        if (config.BasisWindowBars < 6 || config.ExpectedHoldDays <= 0m || config.RoundTripFeeRate < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "BasisWindowBars must be >= 6, ExpectedHoldDays > 0, and RoundTripFeeRate >= 0.");
        }

        if (config.ExitConfirmBars < 1 || config.MinHoldBars < 0 || config.CooldownBarsAfterExit < 0 || config.MaxAdverseEntryBasis < 0m || config.MaxAdverseBasisWiden <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "ExitConfirmBars >= 1, MaxAdverseBasisWiden > 0, and hold/cooldown bounds must be non-negative.");
        }

        if (config.MaxOpenPairs < 1 || config.MaxSinglePairSingleLegWeight <= 0m || config.MaxPortfolioSingleLegWeight <= 0m || config.RebalanceIntervalBars < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Slot count, allocation weights, and RebalanceIntervalBars must be strictly positive.");
        }

        if (config.Leverage <= 0m || config.MaxMarginUtilization <= 0m || config.MaxMarginUtilization > 1m
            || config.MaxVenueNotionalRatio <= 0m || config.MaxVenueNotionalRatio > 1m
            || config.MinVenueMarginHealth <= 0m || config.MinVenueMarginHealth >= 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Leverage and venue margin safety bounds are out of range.");
        }

        if (config.SoftDrawdownLimit < 0m || config.HardDrawdownLimit <= config.SoftDrawdownLimit
            || config.RecoveryDrawdownLimit > config.SoftDrawdownLimit
            || config.DefensiveFloorScale <= 0m || config.DefensiveFloorScale > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Drawdown limits must satisfy 0 <= Recovery <= Soft < Hard and DefensiveFloorScale in (0, 1].");
        }

        _settlementCurrency = Currency.FromCode(config.SettlementCurrency);

        HashSet<string> pairNames = new(StringComparer.Ordinal);
        foreach (CrossVenuePairConfig pairCfg in config.Pairs.OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(pairCfg.Name) || !pairNames.Add(pairCfg.Name))
            {
                throw new ArgumentException($"Pair name '{pairCfg.Name}' must be non-empty and unique.", nameof(config));
            }

            if (pairCfg.VenueAMarketKey == pairCfg.VenueBMarketKey)
            {
                throw new ArgumentException($"Pair '{pairCfg.Name}' cannot use the same instrument for both venues.", nameof(config));
            }

            if (_legs.ContainsKey(pairCfg.VenueAMarketKey) || _legs.ContainsKey(pairCfg.VenueBMarketKey))
            {
                throw new ArgumentException($"Instruments in pair '{pairCfg.Name}' must be disjoint across pairs.", nameof(config));
            }

            LegState legA = new() { MarketKey = pairCfg.VenueAMarketKey, CandleSeries = pairCfg.VenueACandleSeries, IsVenueA = true };
            LegState legB = new() { MarketKey = pairCfg.VenueBMarketKey, CandleSeries = pairCfg.VenueBCandleSeries, IsVenueA = false };
            PairState pair = new() { PairConfig = pairCfg, VenueA = legA, VenueB = legB };

            _legs.Add(legA.MarketKey, legA);
            _legs.Add(legB.MarketKey, legB);
            _fundingLookup.Add(legA.MarketKey, (pair, true));
            _fundingLookup.Add(legB.MarketKey, (pair, false));
            _pairs.Add(pair);
        }

        _orderedKeys.AddRange(_legs.Keys.OrderBy(k => k.Value, StringComparer.Ordinal));
    }

    internal decimal HighWaterMark => _highWaterMark;

    internal bool DrawdownBrakeLatched => _drawdownBrakeLatched;

    internal int BarStepsElapsed => _barStepsElapsed;

    internal int DeltaRepairCount => _deltaRepairCount;

    internal int DeltaCompleteCount => _deltaCompleteCount;

    internal int OrphanFlattenCount => _orphanFlattenCount;

    internal int ExitSweepCount => _exitSweepCount;

    internal int MarginDeriskCount => _marginDeriskCount;

    internal decimal NetPositionOf(MarketKey key) => Portfolio.NetPosition(key);

    internal int TotalSyncedFundingBuckets => _pairs.Sum(p => p.FundingBucketCount);

    internal decimal? FastSpreadEmaOf(string pairName) =>
        _pairs.FirstOrDefault(p => string.Equals(p.PairConfig.Name, pairName, StringComparison.Ordinal))?.FastSpreadEma;

    internal decimal? SlowSpreadEmaOf(string pairName) =>
        _pairs.FirstOrDefault(p => string.Equals(p.PairConfig.Name, pairName, StringComparison.Ordinal))?.SlowSpreadEma;

    internal bool IsPairOpen(string pairName) =>
        _pairs.FirstOrDefault(p => string.Equals(p.PairConfig.Name, pairName, StringComparison.Ordinal))?.IsOpen ?? false;

    internal int PairDirectionOf(string pairName) =>
        _pairs.FirstOrDefault(p => string.Equals(p.PairConfig.Name, pairName, StringComparison.Ordinal))?.Direction ?? 0;

    internal int BasisHistoryCountOf(string pairName) =>
        _pairs.FirstOrDefault(p => string.Equals(p.PairConfig.Name, pairName, StringComparison.Ordinal))?.BasisHistory.Count ?? 0;

    protected override void OnStart()
    {
        foreach (MarketKey key in _orderedKeys)
        {
            LegState leg = _legs[key];
            leg.Instrument = Cache.Instrument(key);
            if (leg.Instrument is null)
            {
                Log.LogError("Instrument {MarketKey} not found in cache; skipping subscription.", key);
                continue;
            }

            SubscribeBars(leg.CandleSeries);
            SubscribeFundingRates(key);
        }
    }

    protected override void OnReset()
    {
        base.OnReset();
        _seenAtCurrentTimestamp.Clear();
        _pendingTimestamp = default;
        _highWaterMark = 0m;
        _drawdownBrakeLatched = false;
        _barStepsElapsed = 0;
        _deltaRepairCount = 0;
        _deltaCompleteCount = 0;
        _orphanFlattenCount = 0;
        _exitSweepCount = 0;
        _marginDeriskCount = 0;

        foreach (LegState leg in _legs.Values)
        {
            leg.LastClose = 0m;
            leg.ActiveOrderId = null;
        }

        foreach (PairState pair in _pairs)
        {
            pair.BasisHistory.Clear();
            pair.PendingBucketA.Clear();
            pair.PendingBucketB.Clear();
            pair.LastSyncedFundingBucket = 0L;
            pair.FastSpreadEma = null;
            pair.SlowSpreadEma = null;
            pair.LastSpread8h = 0m;
            pair.FundingBucketCount = 0;
            pair.IsOpen = false;
            pair.Direction = 0;
            pair.PendingAction = PendingPairAction.None;
            pair.EntryAlignedBasis = 0m;
            pair.BarsHeld = 0;
            pair.ConsecutiveDecayBars = 0;
            pair.CooldownBarsRemaining = 0;
            pair.LastRawBasis = 0m;
            pair.LastExpectedNetEdge = 0m;
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        PersistedState payload = new()
        {
            HighWaterMark = _highWaterMark,
            DrawdownBrakeLatched = _drawdownBrakeLatched,
            BarStepsElapsed = _barStepsElapsed,
            DeltaRepairCount = _deltaRepairCount,
            MarginDeriskCount = _marginDeriskCount,
        };

        foreach (MarketKey key in _orderedKeys)
        {
            LegState leg = _legs[key];
            payload.Legs[key.Value] = new PersistedLegState
            {
                LastClose = leg.LastClose,
                ActiveOrderId = leg.ActiveOrderId?.Value,
            };
        }

        foreach (PairState pair in _pairs)
        {
            PersistedPairState ps = new()
            {
                BasisHistory = new List<decimal>(pair.BasisHistory),
                LastSyncedFundingBucket = pair.LastSyncedFundingBucket,
                FastSpreadEma = pair.FastSpreadEma,
                SlowSpreadEma = pair.SlowSpreadEma,
                LastSpread8h = pair.LastSpread8h,
                FundingBucketCount = pair.FundingBucketCount,
                IsOpen = pair.IsOpen,
                Direction = pair.Direction,
                PendingAction = (int)pair.PendingAction,
                EntryAlignedBasis = pair.EntryAlignedBasis,
                BarsHeld = pair.BarsHeld,
                ConsecutiveDecayBars = pair.ConsecutiveDecayBars,
                CooldownBarsRemaining = pair.CooldownBarsRemaining,
                LastRawBasis = pair.LastRawBasis,
                LastExpectedNetEdge = pair.LastExpectedNetEdge,
            };

            foreach ((long k, decimal v) in pair.PendingBucketA)
            {
                ps.PendingBucketA[k.ToString(System.Globalization.CultureInfo.InvariantCulture)] = v;
            }

            foreach ((long k, decimal v) in pair.PendingBucketB)
            {
                ps.PendingBucketB[k.ToString(System.Globalization.CultureInfo.InvariantCulture)] = v;
            }

            payload.Pairs[pair.PairConfig.Name] = ps;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        return new Dictionary<string, byte[]>(StringComparer.Ordinal) { [StateKey] = bytes };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue(StateKey, out byte[]? bytes) || bytes.Length == 0)
        {
            return;
        }

        PersistedState? restored = JsonSerializer.Deserialize<PersistedState>(bytes);
        if (restored is null)
        {
            return;
        }

        _highWaterMark = restored.HighWaterMark;
        _drawdownBrakeLatched = restored.DrawdownBrakeLatched;
        _barStepsElapsed = restored.BarStepsElapsed;
        _deltaRepairCount = restored.DeltaRepairCount;
        _marginDeriskCount = restored.MarginDeriskCount;

        foreach (MarketKey key in _orderedKeys)
        {
            if (!restored.Legs.TryGetValue(key.Value, out PersistedLegState? saved))
            {
                continue;
            }

            LegState leg = _legs[key];
            leg.LastClose = saved.LastClose;
            leg.ActiveOrderId = string.IsNullOrWhiteSpace(saved.ActiveOrderId)
                ? null
                : new ClientOrderId(saved.ActiveOrderId);
        }

        foreach (PairState pair in _pairs)
        {
            if (!restored.Pairs.TryGetValue(pair.PairConfig.Name, out PersistedPairState? saved))
            {
                continue;
            }

            pair.BasisHistory.Clear();
            pair.BasisHistory.AddRange(saved.BasisHistory);
            pair.PendingBucketA.Clear();
            foreach ((string k, decimal v) in saved.PendingBucketA)
            {
                if (long.TryParse(k, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long b))
                {
                    pair.PendingBucketA[b] = v;
                }
            }

            pair.PendingBucketB.Clear();
            foreach ((string k, decimal v) in saved.PendingBucketB)
            {
                if (long.TryParse(k, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long b))
                {
                    pair.PendingBucketB[b] = v;
                }
            }

            pair.LastSyncedFundingBucket = saved.LastSyncedFundingBucket;
            pair.FastSpreadEma = saved.FastSpreadEma;
            pair.SlowSpreadEma = saved.SlowSpreadEma;
            pair.LastSpread8h = saved.LastSpread8h;
            pair.FundingBucketCount = saved.FundingBucketCount;
            pair.IsOpen = saved.IsOpen;
            pair.Direction = saved.Direction;
            pair.PendingAction = (PendingPairAction)saved.PendingAction;
            pair.EntryAlignedBasis = saved.EntryAlignedBasis;
            pair.BarsHeld = saved.BarsHeld;
            pair.ConsecutiveDecayBars = saved.ConsecutiveDecayBars;
            pair.CooldownBarsRemaining = saved.CooldownBarsRemaining;
            pair.LastRawBasis = saved.LastRawBasis;
            pair.LastExpectedNetEdge = saved.LastExpectedNetEdge;
        }
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (!_fundingLookup.TryGetValue(update.MarketKey, out (PairState Pair, bool IsVenueA) entry))
        {
            return;
        }

        PairState pair = entry.Pair;
        long bucket = CrossVenueArbMath.ToFundingBucket8h(update.EventTime.ToMilliseconds());
        if (bucket <= pair.LastSyncedFundingBucket)
        {
            return;
        }

        Dictionary<long, decimal> target = entry.IsVenueA ? pair.PendingBucketA : pair.PendingBucketB;
        target[bucket] = target.TryGetValue(bucket, out decimal existing) ? existing + update.Rate : update.Rate;

        // Synchronize whenever both venues have reported for the same canonical 8-hour bucket
        // (absorbs Binance +1..15ms timestamp jitter and makes EMA 100% stream-order invariant).
        if (pair.PendingBucketA.TryGetValue(bucket, out decimal rateA)
            && pair.PendingBucketB.TryGetValue(bucket, out decimal rateB))
        {
            decimal spread = rateA - rateB;
            pair.LastSpread8h = spread;
            pair.FastSpreadEma = CrossVenueArbMath.UpdateEma(pair.FastSpreadEma, spread, Config.FastSpreadEmaPeriod);
            pair.SlowSpreadEma = CrossVenueArbMath.UpdateEma(pair.SlowSpreadEma, spread, Config.SlowSpreadEmaPeriod);
            pair.FundingBucketCount++;
            pair.LastSyncedFundingBucket = bucket;

            PruneBucketsUpTo(pair.PendingBucketA, bucket);
            PruneBucketsUpTo(pair.PendingBucketB, bucket);
        }
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision)
        {
            return;
        }

        MarketKey key = bar.CandleSeries.MarketKey;
        if (!_legs.TryGetValue(key, out LegState? leg) || leg.Instrument is null)
        {
            return;
        }

        if (_seenAtCurrentTimestamp.Count > 0 && bar.EventTime != _pendingTimestamp)
        {
            EvaluatePortfolioStep();
            _seenAtCurrentTimestamp.Clear();
        }

        _pendingTimestamp = bar.EventTime;
        leg.LastClose = bar.Close.Value;
        _seenAtCurrentTimestamp.Add(key);

        if (_seenAtCurrentTimestamp.Count == _orderedKeys.Count)
        {
            EvaluatePortfolioStep();
            _seenAtCurrentTimestamp.Clear();
        }
    }

    private void EvaluatePortfolioStep()
    {
        Account? accountA = Portfolio.Account(Config.VenueA);
        Account? accountB = Portfolio.Account(Config.VenueB);
        if (accountA is null || accountB is null)
        {
            return;
        }

        bool anyPairSynced = false;
        foreach (PairState pair in _pairs)
        {
            if (IsPairSynced(pair))
            {
                anyPairSynced = true;
                break;
            }
        }

        if (!anyPairSynced)
        {
            return;
        }

        _barStepsElapsed++;

        // Step 0: Cancel any unfilled resting passive limits from bar T and run mandatory 1-bar atomic delta-repair.
        foreach (MarketKey key in _orderedKeys)
        {
            CancelActiveOrder(_legs[key]);
        }

        ReconcileAndRepairAllPairs(accountA, accountB);

        // Step 1: Compute exact dual-venue margin snapshots after any synchronous Market repairs.
        VenueSnapshot snapA = ComputeVenueSnapshot(accountA, isVenueA: true);
        VenueSnapshot snapB = ComputeVenueSnapshot(accountB, isVenueA: false);
        decimal totalEquity = snapA.Equity + snapB.Equity;
        if (totalEquity <= 0m)
        {
            return;
        }

        // Step 2: Siloed dual-venue margin-health guard (prevents single-venue liquidation without USDT transfers).
        if (EnforceSiloedVenueMarginHealth(ref snapA, ref snapB, accountA, accountB))
        {
            totalEquity = snapA.Equity + snapB.Equity;
            if (totalEquity <= 0m)
            {
                return;
            }
        }

        // Step 3: Smooth portfolio drawdown hysteresis brake on combined dual-venue equity.
        DrawdownBrakeResult ddResult = CrossVenueArbMath.EvaluateDrawdownBrake(
            totalEquity,
            _highWaterMark,
            _drawdownBrakeLatched,
            Config.SoftDrawdownLimit,
            Config.HardDrawdownLimit,
            Config.RecoveryDrawdownLimit,
            Config.DefensiveFloorScale);

        _highWaterMark = ddResult.HighWaterMark;
        _drawdownBrakeLatched = ddResult.DefensiveMode;

        // Step 4: Evaluate per-pair basis & funding-spread state machine.
        List<ArbCandidate> candidates = new(_pairs.Count);
        Dictionary<string, ArbDecision> decisions = new(_pairs.Count, StringComparer.Ordinal);

        foreach (PairState pair in _pairs)
        {
            if (!IsPairSynced(pair))
            {
                candidates.Add(new ArbCandidate(pair.PairConfig.Name, pair.IsOpen, pair.IsOpen, pair.LastExpectedNetEdge));
                decisions[pair.PairConfig.Name] = new ArbDecision(
                    pair.IsOpen ? ArbAction.HoldOpen : ArbAction.HoldFlat,
                    pair.IsOpen,
                    pair.Direction,
                    0m,
                    0m,
                    pair.LastExpectedNetEdge,
                    0m);
                continue;
            }

            if (pair.CooldownBarsRemaining > 0)
            {
                pair.CooldownBarsRemaining--;
            }

            decimal rawBasis = CrossVenueArbMath.ComputeCrossBasis(pair.VenueA.LastClose, pair.VenueB.LastClose);
            pair.LastRawBasis = rawBasis;
            pair.BasisHistory.Add(rawBasis);
            while (pair.BasisHistory.Count > Config.BasisWindowBars)
            {
                pair.BasisHistory.RemoveAt(0);
            }

            bool isReady = pair.FundingBucketCount >= Config.MinFundingBuckets
                && pair.FastSpreadEma.HasValue
                && pair.SlowSpreadEma.HasValue;

            decimal fastEma = pair.FastSpreadEma ?? 0m;
            decimal slowEma = pair.SlowSpreadEma ?? 0m;

            if (pair.IsOpen && (pair.Direction == 1 || pair.Direction == -1))
            {
                decimal alignedFast = pair.Direction * fastEma;
                if (alignedFast <= Config.ExitSpreadRate8h)
                {
                    pair.ConsecutiveDecayBars++;
                }
                else
                {
                    pair.ConsecutiveDecayBars = 0;
                }
            }
            else
            {
                pair.ConsecutiveDecayBars = 0;
            }

            ArbDecision decision = CrossVenueArbMath.EvaluatePairStateMachine(
                isOpen: pair.IsOpen,
                currentDirection: pair.Direction,
                isReady: isReady,
                inCooldown: pair.CooldownBarsRemaining > 0,
                barsHeld: pair.BarsHeld,
                consecutiveDecayBars: pair.ConsecutiveDecayBars,
                entryAlignedBasis: pair.EntryAlignedBasis,
                rawBasis: rawBasis,
                fastSpreadEma: fastEma,
                slowSpreadEma: slowEma,
                entryMinFastSpread8h: Config.EntryMinFastSpread8h,
                entryMinSlowSpread8h: Config.EntryMinSlowSpread8h,
                expectedHoldDays: Config.ExpectedHoldDays,
                roundTripFeeRate: Config.RoundTripFeeRate,
                minNetEdgeOverFees: Config.MinNetEdgeOverFees,
                maxAdverseEntryBasis: Config.MaxAdverseEntryBasis,
                exitSpreadRate8h: Config.ExitSpreadRate8h,
                exitConfirmBars: Config.ExitConfirmBars,
                emergencyAdverseSpread8h: Config.EmergencyAdverseSpread8h,
                maxAdverseBasisWiden: Config.MaxAdverseBasisWiden,
                minHoldBars: Config.MinHoldBars);

            pair.LastExpectedNetEdge = decision.ExpectedNetEdge;
            decisions[pair.PairConfig.Name] = decision;

            candidates.Add(new ArbCandidate(
                pair.PairConfig.Name,
                pair.IsOpen,
                decision.ShouldBeOpen,
                decision.ExpectedNetEdge));
        }

        // Compute slot-rotated single-leg target weights (capped by drawdown brake and max open pairs).
        Dictionary<string, decimal> targetWeights = CrossVenueArbMath.ComputeSlotTargetWeights(
            candidates,
            Config.MaxOpenPairs,
            Config.MaxSinglePairSingleLegWeight,
            Config.MaxPortfolioSingleLegWeight,
            ddResult.ExposureScale);

        // Step 5 (Pass 1): Execute full exits first to free margin on both venues cleanly.
        // Open pairs hold exact locked base-unit quantity until exit/stop/margin-derisk to avoid churn and leg drift.
        foreach (PairState pair in _pairs)
        {
            if (!IsPairSynced(pair))
            {
                continue;
            }

            ArbDecision decision = decisions[pair.PairConfig.Name];
            decimal qA = Portfolio.NetPosition(pair.VenueA.MarketKey);
            decimal qB = Portfolio.NetPosition(pair.VenueB.MarketKey);

            if (pair.IsOpen && (!decision.ShouldBeOpen || targetWeights[pair.PairConfig.Name] <= 0m))
            {
                bool isEmergency = decision.Action is ArbAction.ExitEmergencyInversion or ArbAction.ExitBasisBlowout;
                ClosePairPositions(pair, qA, qB, useImmediateCrossingLimit: isEmergency || !Config.UsePassiveMaker,
                    isEmergency ? "ARB_EMERGENCY_EXIT" : "ARB_EXIT");
                pair.IsOpen = false;
                pair.Direction = 0;
                pair.BarsHeld = 0;
                pair.ConsecutiveDecayBars = 0;
                pair.EntryAlignedBasis = 0m;
                pair.CooldownBarsRemaining = Config.CooldownBarsAfterExit;
                pair.PendingAction = (isEmergency || !Config.UsePassiveMaker)
                    ? PendingPairAction.None
                    : PendingPairAction.Exiting;
            }
        }

        // Refresh dual-venue snapshots after Pass-1 reductions.
        snapA = ComputeVenueSnapshot(accountA, isVenueA: true);
        snapB = ComputeVenueSnapshot(accountB, isVenueA: false);
        totalEquity = snapA.Equity + snapB.Equity;
        if (totalEquity <= 0m)
        {
            return;
        }

        // Check both venues are healthy before opening any new risk.
        if (IsVenueMarginStressed(snapA) || IsVenueMarginStressed(snapB))
        {
            return;
        }

        decimal bottleneckFreeQuote = Math.Min(snapA.FreeQuote, snapB.FreeQuote);
        decimal maxAdditionalSingleLegFromMargin = Math.Max(0m, bottleneckFreeQuote * Config.MaxMarginUtilization * Config.Leverage);
        decimal venueNotionalCap = Math.Min(snapA.Equity, snapB.Equity) * Config.Leverage * Config.MaxVenueNotionalRatio;
        decimal portfolioSingleLegCap = Math.Min(Config.MaxPortfolioSingleLegWeight * totalEquity * ddResult.ExposureScale, venueNotionalCap);
        decimal currentSingleLegNotional = Math.Max(snapA.TotalNotional, snapB.TotalNotional);
        decimal remainingSingleLegBudget = Math.Max(0m, Math.Min(maxAdditionalSingleLegFromMargin, portfolioSingleLegCap - currentSingleLegNotional));

        // Step 6 (Pass 2): Ranked fresh entries only (strictly equal base units across Venue A & B; zero open-pair add churn).
        foreach (PairState pair in _pairs
            .OrderByDescending(p => p.LastExpectedNetEdge)
            .ThenBy(p => p.PairConfig.Name, StringComparer.Ordinal))
        {
            if (!IsPairSynced(pair) || pair.PendingAction != PendingPairAction.None || pair.IsOpen)
            {
                continue;
            }

            if (pair.VenueA.ActiveOrderId is not null || pair.VenueB.ActiveOrderId is not null)
            {
                continue;
            }

            decimal targetWeight = targetWeights[pair.PairConfig.Name];
            if (targetWeight <= 0m || remainingSingleLegBudget <= 0m)
            {
                continue;
            }

            ArbDecision decision = decisions[pair.PairConfig.Name];
            if (!decision.ShouldBeOpen || (decision.TargetDirection != 1 && decision.TargetDirection != -1))
            {
                continue;
            }

            decimal qA = Portfolio.NetPosition(pair.VenueA.MarketKey);
            decimal qB = Portfolio.NetPosition(pair.VenueB.MarketKey);
            if (qA != 0m || qB != 0m)
            {
                continue;
            }

            decimal refPx = Math.Max(pair.VenueA.LastClose, pair.VenueB.LastClose);
            decimal desiredNotional = targetWeight * totalEquity;
            decimal affordableNotional = remainingSingleLegBudget / (1m + Config.FeeReserveRatio);
            decimal singleNotional = Math.Min(desiredNotional, affordableNotional);

            decimal matchedQty = CrossVenueArbMath.ComputeMatchedBaseQuantity(
                singleNotional,
                refPx,
                pair.VenueA.Instrument!.SizeIncrement.Value,
                pair.VenueB.Instrument!.SizeIncrement.Value);

            Quantity qtyA = pair.VenueA.Instrument.MakeQuantity(matchedQty, roundDown: true);
            Quantity qtyB = pair.VenueB.Instrument.MakeQuantity(matchedQty, roundDown: true);

            // Strictly atomic validation: exact equal base units + valid min qty/notional on BOTH exchanges.
            if (matchedQty <= 0m
                || qtyA.Value != qtyB.Value
                || !IsValidOrderSize(pair.VenueA.Instrument, qtyA, pair.VenueA.LastClose)
                || !IsValidOrderSize(pair.VenueB.Instrument, qtyB, pair.VenueB.LastClose))
            {
                continue;
            }

            // Direction +1 = Short Venue A (-Q) / Long Venue B (+Q); -1 = Long Venue A (+Q) / Short Venue B (-Q).
            OrderSide sideA = decision.TargetDirection == 1 ? OrderSide.Sell : OrderSide.Buy;
            OrderSide sideB = decision.TargetDirection == 1 ? OrderSide.Buy : OrderSide.Sell;

            SubmitPairedOrders(pair, sideA, qtyA, sideB, qtyB, reduceOnly: false,
                useImmediateCrossingLimit: !Config.UsePassiveMaker, "ARB_ENTER");

            pair.Direction = decision.TargetDirection;
            pair.EntryAlignedBasis = decision.AlignedBasis;
            pair.ConsecutiveDecayBars = 0;
            pair.BarsHeld = 0;
            if (Config.UsePassiveMaker)
            {
                pair.IsOpen = false;
                pair.PendingAction = PendingPairAction.Entering;
            }
            else
            {
                pair.IsOpen = true;
                pair.PendingAction = PendingPairAction.None;
            }

            decimal spentNotional = (qtyA.Value * refPx) * (1m + Config.FeeReserveRatio);
            remainingSingleLegBudget = Math.Max(0m, remainingSingleLegBudget - spentNotional);
        }
    }

    private void ReconcileAndRepairAllPairs(Account accountA, Account accountB)
    {
        foreach (PairState pair in _pairs)
        {
            if (!IsPairSynced(pair))
            {
                continue;
            }

            decimal qA = Portfolio.NetPosition(pair.VenueA.MarketKey);
            decimal qB = Portfolio.NetPosition(pair.VenueB.MarketKey);
            decimal commonStep = CrossVenueArbMath.ComputeCommonStep(
                pair.VenueA.Instrument!.SizeIncrement.Value,
                pair.VenueB.Instrument!.SizeIncrement.Value);

            if (pair.PendingAction == PendingPairAction.Entering)
            {
                if (qA != 0m && qB != 0m && Math.Sign(qA) == -Math.Sign(qB))
                {
                    // Both passive entry legs filled cleanly on bar T+1.
                    pair.IsOpen = true;
                    pair.PendingAction = PendingPairAction.None;
                    pair.Direction = qA < 0m ? 1 : -1;
                    pair.BarsHeld = 1;
                    pair.ConsecutiveDecayBars = 0;
                    RepairPartialMismatchIfNeeded(pair, qA, qB, commonStep);
                }
                else if (qA == 0m && qB == 0m)
                {
                    // Neither passive leg filled -> clean no-fee reset.
                    pair.IsOpen = false;
                    pair.Direction = 0;
                    pair.PendingAction = PendingPairAction.None;
                    pair.EntryAlignedBasis = 0m;
                    pair.BarsHeld = 0;
                }
                else if ((qA == 0m) != (qB == 0m))
                {
                    // One-leg orphan fill on passive entry: atomic 1-bar Market completion or immediate flatten.
                    _deltaRepairCount++;
                    HandleOneLegOrphanEntry(pair, qA, qB, accountA, accountB);
                }
                else
                {
                    // Unexpected same-sign legs: flatten both immediately via crossing limit at close.
                    _deltaRepairCount++;
                    ClosePairPositions(pair, qA, qB, useImmediateCrossingLimit: true, "ARB_EMERGENCY_FLATTEN");
                    pair.IsOpen = false;
                    pair.Direction = 0;
                    pair.PendingAction = PendingPairAction.None;
                    pair.BarsHeld = 0;
                    pair.CooldownBarsRemaining = Config.CooldownBarsAfterExit;
                }

                continue;
            }

            if (pair.PendingAction == PendingPairAction.Exiting || (!pair.IsOpen && (qA != 0m || qB != 0m)))
            {
                if (qA != 0m || qB != 0m)
                {
                    _deltaRepairCount++;
                    _exitSweepCount++;
                    ClosePairPositions(pair, qA, qB, useImmediateCrossingLimit: true, "ARB_EXIT_SWEEP");
                }

                pair.PendingAction = PendingPairAction.None;
                pair.IsOpen = false;
                pair.Direction = 0;
                pair.BarsHeld = 0;
                continue;
            }

            if (pair.IsOpen)
            {
                if (qA == 0m && qB == 0m)
                {
                    pair.IsOpen = false;
                    pair.Direction = 0;
                    pair.BarsHeld = 0;
                    pair.ConsecutiveDecayBars = 0;
                }
                else if ((qA == 0m) != (qB == 0m) || Math.Sign(qA) == Math.Sign(qB))
                {
                    _deltaRepairCount++;
                    ClosePairPositions(pair, qA, qB, useImmediateCrossingLimit: true, "ARB_EMERGENCY_FLATTEN");
                    pair.IsOpen = false;
                    pair.Direction = 0;
                    pair.BarsHeld = 0;
                    pair.CooldownBarsRemaining = Config.CooldownBarsAfterExit;
                }
                else
                {
                    pair.BarsHeld++;
                    RepairPartialMismatchIfNeeded(pair, qA, qB, commonStep);
                }
            }
        }
    }

    private void HandleOneLegOrphanEntry(
        PairState pair,
        decimal qA,
        decimal qB,
        Account accountA,
        Account accountB)
    {
        bool filledIsA = qA != 0m;
        decimal filledSigned = filledIsA ? qA : qB;
        decimal orphanQty = Math.Abs(filledSigned);
        int impliedDir = filledIsA ? (qA < 0m ? 1 : -1) : (qB > 0m ? 1 : -1);

        LegState missingLeg = filledIsA ? pair.VenueB : pair.VenueA;
        LegState filledLeg = filledIsA ? pair.VenueA : pair.VenueB;
        Account missingAccount = filledIsA ? accountB : accountA;

        decimal alignedFast = impliedDir * (pair.FastSpreadEma ?? 0m);
        decimal alignedSlow = impliedDir * (pair.SlowSpreadEma ?? 0m);
        decimal conservative = Math.Min(alignedFast, alignedSlow);
        decimal rawBasis = CrossVenueArbMath.ComputeCrossBasis(pair.VenueA.LastClose, pair.VenueB.LastClose);
        decimal alignedBasis = impliedDir * rawBasis;
        // Include one-leg taker repair cost conservatively when deciding complete vs flatten.
        decimal edgeWithRepair = CrossVenueArbMath.ComputeExpectedNetEdge(
            conservative,
            alignedBasis,
            Config.ExpectedHoldDays,
            Config.RoundTripFeeRate + 0.0003m);

        decimal freeMissing = missingAccount.BalanceFree(_settlementCurrency)?.Amount ?? 0m;
        decimal requiredMargin = (orphanQty * missingLeg.LastClose) / Config.Leverage * 1.15m;
        Quantity missingQty = missingLeg.Instrument!.MakeQuantity(orphanQty, roundDown: true);

        bool canComplete = edgeWithRepair > 0m
            && alignedBasis >= -Config.MaxAdverseEntryBasis
            && freeMissing >= requiredMargin
            && missingQty.Value == orphanQty
            && IsValidOrderSize(missingLeg.Instrument, missingQty, missingLeg.LastClose);

        if (canComplete)
        {
            _deltaCompleteCount++;
            OrderSide missingSide = filledSigned > 0m ? OrderSide.Sell : OrderSide.Buy;
            // Crossing LimitOrder at LastClose executes immediately at close (0.05% taker) without OHLC bar-range Market slippage.
            LimitOrder completeOrder = OrderFactory.Limit(
                missingLeg.MarketKey,
                missingSide,
                missingQty,
                missingLeg.Instrument.MakePrice(missingLeg.LastClose),
                TimeInForce.Gtc,
                postOnly: false,
                reduceOnly: false,
                tags: ["ARB_DELTA_COMPLETE", pair.PairConfig.Name]);
            missingLeg.ActiveOrderId = completeOrder.ClientOrderId;
            SubmitOrder(completeOrder);

            pair.IsOpen = true;
            pair.Direction = impliedDir;
            pair.PendingAction = PendingPairAction.None;
            pair.EntryAlignedBasis = alignedBasis;
            pair.BarsHeld = 1;
            pair.ConsecutiveDecayBars = 0;
        }
        else
        {
            _orphanFlattenCount++;
            SubmitImmediateClose(filledLeg, filledSigned, "ARB_ORPHAN_FLATTEN", pair.PairConfig.Name);
            pair.IsOpen = false;
            pair.Direction = 0;
            pair.PendingAction = PendingPairAction.None;
            pair.EntryAlignedBasis = 0m;
            pair.BarsHeld = 0;
            pair.CooldownBarsRemaining = Config.CooldownBarsAfterExit;
        }
    }

    private void RepairPartialMismatchIfNeeded(PairState pair, decimal qA, decimal qB, decimal commonStep)
    {
        if (commonStep <= 0m || Math.Abs(qA + qB) < commonStep)
        {
            return;
        }

        _deltaRepairCount++;
        decimal matched = Math.Min(Math.Abs(qA), Math.Abs(qB));
        if (Math.Abs(qA) > matched)
        {
            decimal excess = Math.Abs(qA) - matched;
            OrderSide side = qA > 0m ? OrderSide.Sell : OrderSide.Buy;
            SubmitImmediatePartialReduce(pair.VenueA, excess, side, "ARB_DELTA_REPAIR", pair.PairConfig.Name);
        }

        if (Math.Abs(qB) > matched)
        {
            decimal excess = Math.Abs(qB) - matched;
            OrderSide side = qB > 0m ? OrderSide.Sell : OrderSide.Buy;
            SubmitImmediatePartialReduce(pair.VenueB, excess, side, "ARB_DELTA_REPAIR", pair.PairConfig.Name);
        }
    }

    private bool EnforceSiloedVenueMarginHealth(
        ref VenueSnapshot snapA,
        ref VenueSnapshot snapB,
        Account accountA,
        Account accountB)
    {
        bool anyDerisked = false;

        for (int attempt = 0; attempt < _pairs.Count; attempt++)
        {
            bool aStressed = IsVenueMarginStressed(snapA);
            bool bStressed = IsVenueMarginStressed(snapB);
            if (!aStressed && !bStressed)
            {
                break;
            }

            List<VenuePairExposure> openExposures = new();
            foreach (PairState pair in _pairs)
            {
                if (!pair.IsOpen || !IsPairSynced(pair))
                {
                    continue;
                }

                decimal qA = Portfolio.NetPosition(pair.VenueA.MarketKey);
                decimal qB = Portfolio.NetPosition(pair.VenueB.MarketKey);
                if (qA == 0m && qB == 0m)
                {
                    continue;
                }

                decimal uA = snapA.PairUnrealizedPnl.GetValueOrDefault(pair.PairConfig.Name, 0m);
                decimal uB = snapB.PairUnrealizedPnl.GetValueOrDefault(pair.PairConfig.Name, 0m);
                decimal notl = Math.Max(
                    snapA.PairNotional.GetValueOrDefault(pair.PairConfig.Name, 0m),
                    snapB.PairNotional.GetValueOrDefault(pair.PairConfig.Name, 0m));
                openExposures.Add(new VenuePairExposure(pair.PairConfig.Name, uA, uB, notl));
            }

            string? victimName = CrossVenueArbMath.SelectStressedVenueVictim(openExposures, venueAStressed: aStressed);
            if (victimName is null)
            {
                break;
            }

            PairState? victim = _pairs.FirstOrDefault(p => string.Equals(p.PairConfig.Name, victimName, StringComparison.Ordinal));
            if (victim is null)
            {
                break;
            }

            decimal vqA = Portfolio.NetPosition(victim.VenueA.MarketKey);
            decimal vqB = Portfolio.NetPosition(victim.VenueB.MarketKey);
            ClosePairPositions(victim, vqA, vqB, useImmediateCrossingLimit: true, "ARB_MARGIN_DERISK");
            victim.IsOpen = false;
            victim.Direction = 0;
            victim.PendingAction = PendingPairAction.None;
            victim.BarsHeld = 0;
            victim.ConsecutiveDecayBars = 0;
            victim.EntryAlignedBasis = 0m;
            victim.CooldownBarsRemaining = Config.CooldownBarsAfterExit;
            _marginDeriskCount++;
            anyDerisked = true;

            snapA = ComputeVenueSnapshot(accountA, isVenueA: true);
            snapB = ComputeVenueSnapshot(accountB, isVenueA: false);
        }

        return anyDerisked;
    }

    private bool IsVenueMarginStressed(VenueSnapshot snap)
    {
        if (snap.TotalNotional <= 0m)
        {
            return false;
        }

        if (snap.Equity <= 0m)
        {
            return true;
        }

        decimal health = snap.Equity / snap.TotalNotional;
        if (health < Config.MinVenueMarginHealth)
        {
            return true;
        }

        return snap.FreeQuote < (snap.Equity * Config.MinVenueFreeMarginRatio);
    }

    private VenueSnapshot ComputeVenueSnapshot(Account account, bool isVenueA)
    {
        decimal walletBalance = account.BalanceTotal(_settlementCurrency)?.Amount
            ?? account.BalanceFree(_settlementCurrency)?.Amount
            ?? 0m;
        decimal freeQuote = account.BalanceFree(_settlementCurrency)?.Amount ?? 0m;

        decimal totalUnrealized = 0m;
        decimal totalNotional = 0m;
        Dictionary<string, decimal> pairUnrealized = new(_pairs.Count, StringComparer.Ordinal);
        Dictionary<string, decimal> pairNotional = new(_pairs.Count, StringComparer.Ordinal);

        foreach (PairState pair in _pairs)
        {
            LegState leg = isVenueA ? pair.VenueA : pair.VenueB;
            if (leg.Instrument is null || leg.LastClose <= 0m)
            {
                continue;
            }

            decimal legUnrealized = 0m;
            decimal legNotional = 0m;
            foreach (Position pos in Cache.PositionsOpen(marketKey: leg.MarketKey, strategyId: StrategyId))
            {
                if (pos.SignedQuantity != 0m)
                {
                    decimal mult = leg.Instrument.Multiplier.Value;
                    legUnrealized += (leg.LastClose - pos.AvgPxOpen) * pos.SignedQuantity * mult;
                    legNotional += Math.Abs(pos.SignedQuantity) * leg.LastClose * mult;
                }
            }

            totalUnrealized += legUnrealized;
            totalNotional += legNotional;
            pairUnrealized[pair.PairConfig.Name] = legUnrealized;
            pairNotional[pair.PairConfig.Name] = legNotional;
        }

        return new VenueSnapshot(walletBalance + totalUnrealized, freeQuote, totalNotional, pairUnrealized, pairNotional);
    }

    private bool IsPairSynced(PairState pair) =>
        _seenAtCurrentTimestamp.Contains(pair.VenueA.MarketKey)
        && _seenAtCurrentTimestamp.Contains(pair.VenueB.MarketKey)
        && pair.VenueA.Instrument is not null
        && pair.VenueB.Instrument is not null
        && pair.VenueA.LastClose > 0m
        && pair.VenueB.LastClose > 0m;

    private void ClosePairPositions(PairState pair, decimal qA, decimal qB, bool useImmediateCrossingLimit, string tag)
    {
        if (useImmediateCrossingLimit)
        {
            if (qA != 0m)
            {
                SubmitImmediateClose(pair.VenueA, qA, tag, pair.PairConfig.Name);
            }

            if (qB != 0m)
            {
                SubmitImmediateClose(pair.VenueB, qB, tag, pair.PairConfig.Name);
            }

            return;
        }

        if (qA != 0m)
        {
            SubmitPassiveClose(pair.VenueA, qA, tag, pair.PairConfig.Name);
        }

        if (qB != 0m)
        {
            SubmitPassiveClose(pair.VenueB, qB, tag, pair.PairConfig.Name);
        }
    }

    private void SubmitPairedOrders(
        PairState pair,
        OrderSide sideA,
        Quantity qtyA,
        OrderSide sideB,
        Quantity qtyB,
        bool reduceOnly,
        bool useImmediateCrossingLimit,
        string tag)
    {
        if (useImmediateCrossingLimit)
        {
            // Synchronous crossing LimitOrder at bar LastClose: fills both legs simultaneously at honest 0.05% taker fee
            // without triggering OrderMatchingEngine's (bar.High - close)/2 MarketOrder bar-range penalty or one-leg drift.
            LimitOrder ordA = OrderFactory.Limit(
                pair.VenueA.MarketKey,
                sideA,
                qtyA,
                pair.VenueA.Instrument!.MakePrice(pair.VenueA.LastClose),
                TimeInForce.Gtc,
                postOnly: false,
                reduceOnly: reduceOnly,
                tags: [tag, pair.PairConfig.Name]);

            LimitOrder ordB = OrderFactory.Limit(
                pair.VenueB.MarketKey,
                sideB,
                qtyB,
                pair.VenueB.Instrument!.MakePrice(pair.VenueB.LastClose),
                TimeInForce.Gtc,
                postOnly: false,
                reduceOnly: reduceOnly,
                tags: [tag, pair.PairConfig.Name]);

            pair.VenueA.ActiveOrderId = ordA.ClientOrderId;
            pair.VenueB.ActiveOrderId = ordB.ClientOrderId;
            SubmitOrder(ordA);
            SubmitOrder(ordB);
            return;
        }

        decimal pxA = CrossVenueArbMath.ComputePassivePostOnlyPrice(
            pair.VenueA.LastClose,
            pair.VenueA.Instrument!.PriceIncrement.Value,
            sideA == OrderSide.Buy,
            Config.PassiveOffsetBps);

        decimal pxB = CrossVenueArbMath.ComputePassivePostOnlyPrice(
            pair.VenueB.LastClose,
            pair.VenueB.Instrument!.PriceIncrement.Value,
            sideB == OrderSide.Buy,
            Config.PassiveOffsetBps);

        LimitOrder limA = OrderFactory.Limit(
            pair.VenueA.MarketKey,
            sideA,
            qtyA,
            pair.VenueA.Instrument.MakePrice(pxA),
            TimeInForce.Gtc,
            postOnly: true,
            reduceOnly: reduceOnly,
            tags: [tag, pair.PairConfig.Name]);

        LimitOrder limB = OrderFactory.Limit(
            pair.VenueB.MarketKey,
            sideB,
            qtyB,
            pair.VenueB.Instrument.MakePrice(pxB),
            TimeInForce.Gtc,
            postOnly: true,
            reduceOnly: reduceOnly,
            tags: [tag, pair.PairConfig.Name]);

        pair.VenueA.ActiveOrderId = limA.ClientOrderId;
        pair.VenueB.ActiveOrderId = limB.ClientOrderId;
        SubmitOrder(limA);
        SubmitOrder(limB);
    }

    private void SubmitPassiveClose(LegState leg, decimal signedPos, string tag, string pairName)
    {
        if (leg.Instrument is null || signedPos == 0m)
        {
            return;
        }

        Quantity closeQty = leg.Instrument.MakeQuantity(Math.Abs(signedPos), roundDown: true);
        if (!IsValidOrderSize(leg.Instrument, closeQty, leg.LastClose))
        {
            return;
        }

        OrderSide side = signedPos > 0m ? OrderSide.Sell : OrderSide.Buy;
        decimal px = CrossVenueArbMath.ComputePassivePostOnlyPrice(
            leg.LastClose,
            leg.Instrument.PriceIncrement.Value,
            side == OrderSide.Buy,
            Config.PassiveOffsetBps);

        LimitOrder order = OrderFactory.Limit(
            leg.MarketKey,
            side,
            closeQty,
            leg.Instrument.MakePrice(px),
            TimeInForce.Gtc,
            postOnly: true,
            reduceOnly: true,
            tags: [tag, pairName]);
        leg.ActiveOrderId = order.ClientOrderId;
        SubmitOrder(order);
    }

    private void SubmitImmediateClose(LegState leg, decimal signedPos, string tag, string pairName)
    {
        if (leg.Instrument is null || signedPos == 0m)
        {
            return;
        }

        Quantity closeQty = leg.Instrument.MakeQuantity(Math.Abs(signedPos), roundDown: true);
        if (closeQty.Value <= 0m)
        {
            return;
        }

        OrderSide side = signedPos > 0m ? OrderSide.Sell : OrderSide.Buy;
        LimitOrder order = OrderFactory.Limit(
            leg.MarketKey,
            side,
            closeQty,
            leg.Instrument.MakePrice(leg.LastClose),
            TimeInForce.Gtc,
            postOnly: false,
            reduceOnly: true,
            tags: [tag, pairName]);
        leg.ActiveOrderId = order.ClientOrderId;
        SubmitOrder(order);
    }

    private void SubmitImmediatePartialReduce(LegState leg, decimal qty, OrderSide side, string tag, string pairName)
    {
        if (leg.Instrument is null || qty <= 0m)
        {
            return;
        }

        Quantity rounded = leg.Instrument.MakeQuantity(qty, roundDown: true);
        if (rounded.Value <= 0m)
        {
            return;
        }

        LimitOrder order = OrderFactory.Limit(
            leg.MarketKey,
            side,
            rounded,
            leg.Instrument.MakePrice(leg.LastClose),
            TimeInForce.Gtc,
            postOnly: false,
            reduceOnly: true,
            tags: [tag, pairName]);
        leg.ActiveOrderId = order.ClientOrderId;
        SubmitOrder(order);
    }

    private void CancelActiveOrder(LegState leg)
    {
        if (leg.ActiveOrderId is not { } orderId)
        {
            return;
        }

        Order? order = Cache.Order(orderId);
        if (order is { IsClosed: false } && order.Status != OrderStatus.PendingCancel)
        {
            CancelOrder(order);
        }

        leg.ActiveOrderId = null;
    }

    private bool IsValidOrderSize(Instrument instrument, Quantity quantity, decimal referencePrice)
    {
        if (quantity.Value <= 0m)
        {
            return false;
        }

        if (instrument.MinQuantity is { } minQty && quantity.Value < minQty.Value)
        {
            return false;
        }

        decimal notional = quantity.Value * referencePrice;
        if (notional < Config.MinOrderNotionalQuote)
        {
            return false;
        }

        if (instrument.MinNotional is { } minNotional && notional < minNotional.Amount)
        {
            return false;
        }

        return true;
    }

    private static void PruneBucketsUpTo(Dictionary<long, decimal> dict, long maxBucket)
    {
        List<long>? toRemove = null;
        foreach (long k in dict.Keys)
        {
            if (k <= maxBucket)
            {
                toRemove ??= new List<long>();
                toRemove.Add(k);
            }
        }

        if (toRemove is not null)
        {
            foreach (long k in toRemove)
            {
                dict.Remove(k);
            }
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (_legs.TryGetValue(e.MarketKey, out LegState? leg) && leg.ActiveOrderId == e.ClientOrderId)
        {
            Order? ord = Cache.Order(e.ClientOrderId);
            if (ord is null || ord.IsClosed)
            {
                leg.ActiveOrderId = null;
            }
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (_legs.TryGetValue(e.MarketKey, out LegState? leg) && leg.ActiveOrderId == e.ClientOrderId)
        {
            leg.ActiveOrderId = null;
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        if (_legs.TryGetValue(e.MarketKey, out LegState? leg) && leg.ActiveOrderId == e.ClientOrderId)
        {
            leg.ActiveOrderId = null;
        }
    }

    protected override void OnStop()
    {
        CancelAllOrdersAllInstruments();
        foreach (LegState leg in _legs.Values)
        {
            leg.ActiveOrderId = null;
        }
    }
}

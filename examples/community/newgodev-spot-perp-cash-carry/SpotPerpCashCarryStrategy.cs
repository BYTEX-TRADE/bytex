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

namespace Newgodev.Strategies.SpotPerpCashCarry;

public sealed record CashCarryPairConfig
{
    public required string Name { get; init; }

    public required MarketKey SpotMarketKey { get; init; }

    public required CandleSeries SpotCandleSeries { get; init; }

    public required MarketKey PerpMarketKey { get; init; }

    public required CandleSeries PerpCandleSeries { get; init; }
}

public sealed record SpotPerpCashCarryConfig : StrategyConfig
{
    public required Venue Venue { get; init; }

    public required IReadOnlyList<CashCarryPairConfig> Pairs { get; init; }

    public string SettlementCurrency { get; init; } = "USDT";

    public int FastFundingEmaPeriod { get; init; } = 9;

    public int SlowFundingEmaPeriod { get; init; } = 42;

    public int MinFundingSamples { get; init; } = 9;

    public int BasisWindowBars { get; init; } = 90;

    public decimal EntryMinFundingRate { get; init; } = 0.00007m;

    public decimal ExpectedHoldDays { get; init; } = 21m;

    public decimal RoundTripFeeRate { get; init; } = 0.0030m;

    public decimal MinNetEdgeOverFees { get; init; } = 0.0015m;

    public decimal MaxEntryBackwardation { get; init; } = 0.0020m;

    public decimal ExitFundingRate { get; init; } = 0.00000m;

    public int ExitConfirmBars { get; init; } = 6;

    public decimal EmergencyNegativeFundingRate { get; init; } = -0.00010m;

    public decimal MaxAdverseBasisWiden { get; init; } = 0.0250m;

    public int MinHoldBars { get; init; } = 18;

    public int CooldownBarsAfterExit { get; init; } = 6;

    public decimal MaxSinglePairSingleLegWeight { get; init; } = 0.40m;

    public decimal MaxPortfolioSingleLegWeight { get; init; } = 0.85m;

    public int RebalanceIntervalBars { get; init; } = 18;

    public decimal RebalanceDeadband { get; init; } = 0.10m;

    public decimal MaxMarginUtilization { get; init; } = 0.85m;

    public decimal Leverage { get; init; } = 2.0m;

    public decimal SoftDrawdownLimit { get; init; } = 0.04m;

    public decimal HardDrawdownLimit { get; init; } = 0.08m;

    public decimal RecoveryDrawdownLimit { get; init; } = 0.02m;

    public decimal DefensiveFloorScale { get; init; } = 0.50m;

    public decimal MinOrderNotionalQuote { get; init; } = 25m;

    public decimal FeeReserveRatio { get; init; } = 0.0020m;
}

/// <summary>
/// Institutional 4-Major Delta-Neutral Spot + Perpetual Cash-and-Carry Basis Arbitrage Strategy.
/// Pairs Long Spot (+Q) against Short USD-M Perpetual (-Q) across BTC, ETH, SOL, and BNB on a single
/// portfolio-margin venue so directional price swings cancel out while harvesting persistent 8-hour perpetual
/// funding payments and contango basis convergence.
/// Features:
///   - 100% pure-decimal math (zero IEEE-754 floating-point operations)
///   - Dual-speed funding EWMA (fast exit detector + slow structural carry floor) via SubscribeFundingRates
///   - Synchronized Spot-Perp basis tracking, rolling basis Z-score, backwardation filter, and basis blowout stop
///   - Fee-amortized net carry edge gate over full Spot (0.10%) + Perp (0.05%) round-trip taker fees
///   - Yield-proportional risk-budgeted allocation with exact base-unit quantity matching (Q_spot == Q_perp)
///   - Pair-atomic two-pass margin-safe LimitOrder execution + smooth drawdown hysteresis + full OnSave/OnLoad.
/// </summary>
public sealed class SpotPerpCashCarryStrategy : Strategy<SpotPerpCashCarryConfig>
{
    private const string StateKey = "spot_perp_cash_carry_state_v1";

    private sealed class LegState
    {
        public required MarketKey MarketKey { get; init; }

        public required CandleSeries CandleSeries { get; init; }

        public required bool IsPerp { get; init; }

        public Instrument? Instrument { get; set; }

        public decimal LastClose { get; set; }

        public ClientOrderId? ActiveOrderId { get; set; }
    }

    private sealed class PairState
    {
        public required CashCarryPairConfig PairConfig { get; init; }

        public required LegState Spot { get; init; }

        public required LegState Perp { get; init; }

        public List<decimal> BasisHistory { get; } = new();

        public decimal? FastFundingEma { get; set; }

        public decimal? SlowFundingEma { get; set; }

        public decimal LastFundingRate { get; set; }

        public int FundingUpdateCount { get; set; }

        public bool IsOpen { get; set; }

        public decimal EntryBasis { get; set; }

        public int BarsHeld { get; set; }

        public int ConsecutiveNegativeBars { get; set; }

        public int CooldownBarsRemaining { get; set; }

        public decimal LastBasis { get; set; }

        public decimal LastExpectedNetEdge { get; set; }
    }

    private sealed class PersistedState
    {
        public decimal HighWaterMark { get; set; }

        public bool DrawdownBrakeLatched { get; set; }

        public int BarStepsElapsed { get; set; }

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

        public decimal? FastFundingEma { get; set; }

        public decimal? SlowFundingEma { get; set; }

        public decimal LastFundingRate { get; set; }

        public int FundingUpdateCount { get; set; }

        public bool IsOpen { get; set; }

        public decimal EntryBasis { get; set; }

        public int BarsHeld { get; set; }

        public int ConsecutiveNegativeBars { get; set; }

        public int CooldownBarsRemaining { get; set; }

        public decimal LastBasis { get; set; }

        public decimal LastExpectedNetEdge { get; set; }
    }

    private readonly Dictionary<MarketKey, LegState> _legs = new();
    private readonly Dictionary<MarketKey, PairState> _pairByPerpKey = new();
    private readonly List<MarketKey> _orderedKeys = new();
    private readonly List<PairState> _pairs = new();
    private readonly HashSet<MarketKey> _seenAtCurrentTimestamp = new();
    private readonly Currency _settlementCurrency;
    private UnixNanos _pendingTimestamp;
    private decimal _highWaterMark;
    private bool _drawdownBrakeLatched;
    private int _barStepsElapsed;

    public SpotPerpCashCarryStrategy(SpotPerpCashCarryConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Pairs is null || config.Pairs.Count == 0)
        {
            throw new ArgumentException("At least one Spot+Perp cash-and-carry pair must be configured.", nameof(config));
        }

        if (config.FastFundingEmaPeriod < 1 || config.SlowFundingEmaPeriod < config.FastFundingEmaPeriod || config.MinFundingSamples < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Funding EMA periods must satisfy 1 <= Fast <= Slow and MinFundingSamples >= 1.");
        }

        if (config.BasisWindowBars < 6 || config.ExpectedHoldDays <= 0m || config.RoundTripFeeRate < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "BasisWindowBars must be >= 6, ExpectedHoldDays > 0, and RoundTripFeeRate >= 0.");
        }

        if (config.ExitConfirmBars < 1 || config.MinHoldBars < 0 || config.CooldownBarsAfterExit < 0 || config.MaxEntryBackwardation < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "ExitConfirmBars >= 1 and hold/cooldown/backwardation bounds must be non-negative.");
        }

        if (config.MaxSinglePairSingleLegWeight <= 0m || config.MaxPortfolioSingleLegWeight <= 0m || config.RebalanceIntervalBars < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Allocation weights and RebalanceIntervalBars must be strictly positive.");
        }

        if (config.Leverage <= 0m || config.MaxMarginUtilization <= 0m || config.MaxMarginUtilization > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Leverage must be positive and MaxMarginUtilization must be in (0, 1].");
        }

        if (config.SoftDrawdownLimit < 0m || config.HardDrawdownLimit <= config.SoftDrawdownLimit || config.RecoveryDrawdownLimit > config.SoftDrawdownLimit || config.DefensiveFloorScale <= 0m || config.DefensiveFloorScale > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Drawdown limits must satisfy 0 <= Recovery <= Soft < Hard and DefensiveFloorScale in (0, 1].");
        }

        _settlementCurrency = Currency.FromCode(config.SettlementCurrency);

        HashSet<string> pairNames = new(StringComparer.Ordinal);
        foreach (CashCarryPairConfig pairCfg in config.Pairs.OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(pairCfg.Name) || !pairNames.Add(pairCfg.Name))
            {
                throw new ArgumentException($"Pair name '{pairCfg.Name}' must be non-empty and unique.", nameof(config));
            }

            if (pairCfg.SpotMarketKey == pairCfg.PerpMarketKey)
            {
                throw new ArgumentException($"Pair '{pairCfg.Name}' cannot use the same instrument for both Spot and Perp legs.", nameof(config));
            }

            if (_legs.ContainsKey(pairCfg.SpotMarketKey) || _legs.ContainsKey(pairCfg.PerpMarketKey))
            {
                throw new ArgumentException($"Instruments in pair '{pairCfg.Name}' must be disjoint from other configured pairs.", nameof(config));
            }

            LegState spot = new() { MarketKey = pairCfg.SpotMarketKey, CandleSeries = pairCfg.SpotCandleSeries, IsPerp = false };
            LegState perp = new() { MarketKey = pairCfg.PerpMarketKey, CandleSeries = pairCfg.PerpCandleSeries, IsPerp = true };
            PairState pair = new() { PairConfig = pairCfg, Spot = spot, Perp = perp };

            _legs.Add(spot.MarketKey, spot);
            _legs.Add(perp.MarketKey, perp);
            _pairByPerpKey.Add(perp.MarketKey, pair);
            _pairs.Add(pair);
        }

        _orderedKeys.AddRange(_legs.Keys.OrderBy(k => k.Value, StringComparer.Ordinal));
    }

    internal decimal HighWaterMark => _highWaterMark;

    internal bool DrawdownBrakeLatched => _drawdownBrakeLatched;

    internal int BarStepsElapsed => _barStepsElapsed;

    internal int TotalFundingUpdatesObserved => _pairs.Sum(p => p.FundingUpdateCount);

    internal decimal? FastFundingEmaOf(string pairName) =>
        _pairs.FirstOrDefault(p => string.Equals(p.PairConfig.Name, pairName, StringComparison.Ordinal))?.FastFundingEma;

    internal decimal? SlowFundingEmaOf(string pairName) =>
        _pairs.FirstOrDefault(p => string.Equals(p.PairConfig.Name, pairName, StringComparison.Ordinal))?.SlowFundingEma;

    internal bool IsPairOpen(string pairName) =>
        _pairs.FirstOrDefault(p => string.Equals(p.PairConfig.Name, pairName, StringComparison.Ordinal))?.IsOpen ?? false;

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
            if (leg.IsPerp)
            {
                SubscribeFundingRates(key);
            }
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

        foreach (LegState leg in _legs.Values)
        {
            leg.LastClose = 0m;
            leg.ActiveOrderId = null;
        }

        foreach (PairState pair in _pairs)
        {
            pair.BasisHistory.Clear();
            pair.FastFundingEma = null;
            pair.SlowFundingEma = null;
            pair.LastFundingRate = 0m;
            pair.FundingUpdateCount = 0;
            pair.IsOpen = false;
            pair.EntryBasis = 0m;
            pair.BarsHeld = 0;
            pair.ConsecutiveNegativeBars = 0;
            pair.CooldownBarsRemaining = 0;
            pair.LastBasis = 0m;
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
            payload.Pairs[pair.PairConfig.Name] = new PersistedPairState
            {
                BasisHistory = new List<decimal>(pair.BasisHistory),
                FastFundingEma = pair.FastFundingEma,
                SlowFundingEma = pair.SlowFundingEma,
                LastFundingRate = pair.LastFundingRate,
                FundingUpdateCount = pair.FundingUpdateCount,
                IsOpen = pair.IsOpen,
                EntryBasis = pair.EntryBasis,
                BarsHeld = pair.BarsHeld,
                ConsecutiveNegativeBars = pair.ConsecutiveNegativeBars,
                CooldownBarsRemaining = pair.CooldownBarsRemaining,
                LastBasis = pair.LastBasis,
                LastExpectedNetEdge = pair.LastExpectedNetEdge,
            };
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
            pair.FastFundingEma = saved.FastFundingEma;
            pair.SlowFundingEma = saved.SlowFundingEma;
            pair.LastFundingRate = saved.LastFundingRate;
            pair.FundingUpdateCount = saved.FundingUpdateCount;
            pair.IsOpen = saved.IsOpen;
            pair.EntryBasis = saved.EntryBasis;
            pair.BarsHeld = saved.BarsHeld;
            pair.ConsecutiveNegativeBars = saved.ConsecutiveNegativeBars;
            pair.CooldownBarsRemaining = saved.CooldownBarsRemaining;
            pair.LastBasis = saved.LastBasis;
            pair.LastExpectedNetEdge = saved.LastExpectedNetEdge;
        }
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (!_pairByPerpKey.TryGetValue(update.MarketKey, out PairState? pair))
        {
            return;
        }

        pair.LastFundingRate = update.Rate;
        pair.FastFundingEma = CashCarryMath.UpdateEma(pair.FastFundingEma, update.Rate, Config.FastFundingEmaPeriod);
        pair.SlowFundingEma = CashCarryMath.UpdateEma(pair.SlowFundingEma, update.Rate, Config.SlowFundingEmaPeriod);
        pair.FundingUpdateCount++;
    }

    protected override void OnBar(Bar bar)
    {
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

    private decimal ComputeMarginEquity(Account account)
    {
        decimal walletBalance = account.BalanceTotal(_settlementCurrency)?.Amount
            ?? account.BalanceFree(_settlementCurrency)?.Amount
            ?? 0m;

        decimal unrealized = 0m;
        foreach (MarketKey key in _orderedKeys)
        {
            LegState leg = _legs[key];
            if (leg.Instrument is null || leg.LastClose <= 0m)
            {
                continue;
            }

            foreach (Position pos in Cache.PositionsOpen(marketKey: key, strategyId: StrategyId))
            {
                if (pos.SignedQuantity != 0m)
                {
                    unrealized += (leg.LastClose - pos.AvgPxOpen) * pos.SignedQuantity * leg.Instrument.Multiplier.Value;
                }
            }
        }

        return walletBalance + unrealized;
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

    private void EvaluatePortfolioStep()
    {
        Account? account = Portfolio.Account(Config.Venue);
        if (account is null)
        {
            return;
        }

        decimal equity = ComputeMarginEquity(account);
        if (equity <= 0m)
        {
            return;
        }

        // Only advance synchronized cash-and-carry clock when at least one pair has both Spot and Perp synced.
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

        DrawdownBrakeResult ddResult = CashCarryMath.EvaluateDrawdownBrake(
            equity,
            _highWaterMark,
            _drawdownBrakeLatched,
            Config.SoftDrawdownLimit,
            Config.HardDrawdownLimit,
            Config.RecoveryDrawdownLimit,
            Config.DefensiveFloorScale);

        _highWaterMark = ddResult.HighWaterMark;
        _drawdownBrakeLatched = ddResult.DefensiveMode;
        _barStepsElapsed++;

        foreach (MarketKey key in _orderedKeys)
        {
            CancelActiveOrder(_legs[key]);
        }

        List<CarryCandidate> candidates = new(_pairs.Count);
        Dictionary<string, CarryAction> actions = new(_pairs.Count, StringComparer.Ordinal);
        bool anyTransition = false;

        foreach (PairState pair in _pairs)
        {
            if (!IsPairSynced(pair))
            {
                candidates.Add(new CarryCandidate(pair.PairConfig.Name, pair.IsOpen, pair.LastExpectedNetEdge));
                actions[pair.PairConfig.Name] = pair.IsOpen ? CarryAction.HoldOpen : CarryAction.HoldFlat;
                continue;
            }

            if (pair.CooldownBarsRemaining > 0)
            {
                pair.CooldownBarsRemaining--;
            }

            decimal spotPos = Portfolio.NetPosition(pair.Spot.MarketKey);
            decimal perpPos = Portfolio.NetPosition(pair.Perp.MarketKey);
            if (pair.IsOpen)
            {
                if (spotPos == 0m && perpPos == 0m)
                {
                    pair.IsOpen = false;
                    pair.EntryBasis = 0m;
                    pair.BarsHeld = 0;
                    pair.ConsecutiveNegativeBars = 0;
                }
                else
                {
                    pair.BarsHeld++;
                }
            }

            decimal basis = CashCarryMath.ComputeBasis(pair.Spot.LastClose, pair.Perp.LastClose);
            pair.LastBasis = basis;
            pair.BasisHistory.Add(basis);
            if (pair.BasisHistory.Count > Config.BasisWindowBars)
            {
                pair.BasisHistory.RemoveAt(0);
            }

            bool fundingReady = pair.FundingUpdateCount >= Config.MinFundingSamples
                && pair.FastFundingEma.HasValue
                && pair.SlowFundingEma.HasValue;

            decimal fastEma = pair.FastFundingEma ?? 0m;
            decimal slowEma = pair.SlowFundingEma ?? 0m;

            if (pair.IsOpen && fundingReady && fastEma <= Config.ExitFundingRate)
            {
                pair.ConsecutiveNegativeBars++;
            }
            else
            {
                pair.ConsecutiveNegativeBars = 0;
            }

            CarryDecision decision = CashCarryMath.EvaluatePairStateMachine(
                pair.IsOpen,
                fundingReady,
                pair.CooldownBarsRemaining > 0,
                pair.BarsHeld,
                pair.ConsecutiveNegativeBars,
                pair.EntryBasis,
                basis,
                fastEma,
                slowEma,
                Config.EntryMinFundingRate,
                Config.ExpectedHoldDays,
                Config.RoundTripFeeRate,
                Config.MinNetEdgeOverFees,
                Config.MaxEntryBackwardation,
                Config.ExitFundingRate,
                Config.ExitConfirmBars,
                Config.EmergencyNegativeFundingRate,
                Config.MaxAdverseBasisWiden,
                Config.MinHoldBars);

            pair.LastExpectedNetEdge = decision.ExpectedNetEdge;
            actions[pair.PairConfig.Name] = decision.Action;

            switch (decision.Action)
            {
                case CarryAction.EnterCarry:
                    pair.IsOpen = true;
                    pair.EntryBasis = basis;
                    pair.BarsHeld = 0;
                    pair.ConsecutiveNegativeBars = 0;
                    anyTransition = true;
                    break;

                case CarryAction.ExitNegativeFunding:
                case CarryAction.ExitEmergencyFunding:
                case CarryAction.ExitBasisBlowout:
                    pair.IsOpen = false;
                    pair.EntryBasis = 0m;
                    pair.BarsHeld = 0;
                    pair.ConsecutiveNegativeBars = 0;
                    pair.CooldownBarsRemaining = Config.CooldownBarsAfterExit;
                    anyTransition = true;
                    break;
            }

            candidates.Add(new CarryCandidate(pair.PairConfig.Name, pair.IsOpen, decision.ExpectedNetEdge));
        }

        Dictionary<string, decimal> targetSingleLegWeights = CashCarryMath.ComputeCarryAllocations(
            candidates,
            Config.MaxSinglePairSingleLegWeight,
            Config.MaxPortfolioSingleLegWeight,
            ddResult.ExposureScale);

        bool scheduledRebalance = Config.RebalanceIntervalBars <= 1 || (_barStepsElapsed % Config.RebalanceIntervalBars) == 0;

        // Pass 1: Flatten exiting pairs, repair any orphan leg imbalance, and trim over-allocated active pairs to release margin first.
        foreach (PairState pair in _pairs)
        {
            if (!IsPairSynced(pair))
            {
                continue;
            }

            decimal spotPos = Portfolio.NetPosition(pair.Spot.MarketKey);
            decimal perpPos = Portfolio.NetPosition(pair.Perp.MarketKey);

            if (!pair.IsOpen)
            {
                if (spotPos != 0m)
                {
                    SubmitReduceClose(pair.Spot, spotPos, "CARRY_EXIT_SPOT", pair.PairConfig.Name);
                }

                if (perpPos != 0m)
                {
                    SubmitReduceClose(pair.Perp, perpPos, "CARRY_EXIT_PERP", pair.PairConfig.Name);
                }

                continue;
            }

            // Repair any unexpected base-unit delta mismatch on an open carry pair.
            if (spotPos != 0m && perpPos != 0m && Math.Abs(spotPos + perpPos) >= Math.Max(pair.Spot.Instrument!.SizeIncrement.Value, pair.Perp.Instrument!.SizeIncrement.Value))
            {
                decimal commonQty = Math.Min(Math.Max(0m, spotPos), Math.Max(0m, -perpPos));
                if (spotPos > commonQty)
                {
                    SubmitReducePartial(pair.Spot, spotPos - commonQty, OrderSide.Sell, "CARRY_DELTA_FIX", pair.PairConfig.Name);
                }

                if (-perpPos > commonQty)
                {
                    SubmitReducePartial(pair.Perp, (-perpPos) - commonQty, OrderSide.Buy, "CARRY_DELTA_FIX", pair.PairConfig.Name);
                }

                continue;
            }

            if ((scheduledRebalance || anyTransition) && spotPos > 0m && perpPos < 0m)
            {
                decimal refPx = Math.Max(pair.Spot.LastClose, pair.Perp.LastClose);
                decimal currentSingleWeight = (Math.Min(spotPos, -perpPos) * refPx) / equity;
                decimal targetSingleWeight = targetSingleLegWeights[pair.PairConfig.Name];

                if (targetSingleWeight < currentSingleWeight && (currentSingleWeight - targetSingleWeight) >= Config.RebalanceDeadband)
                {
                    decimal trimNotional = (currentSingleWeight - targetSingleWeight) * equity;
                    decimal matchedTrim = CashCarryMath.ComputeMatchedBaseQuantity(
                        trimNotional,
                        refPx,
                        pair.Spot.Instrument!.SizeIncrement.Value,
                        pair.Perp.Instrument!.SizeIncrement.Value);
                    matchedTrim = Math.Min(matchedTrim, Math.Min(spotPos, -perpPos));

                    if (matchedTrim > 0m)
                    {
                        Quantity spotTrim = pair.Spot.Instrument.MakeQuantity(matchedTrim, roundDown: true);
                        Quantity perpTrim = pair.Perp.Instrument.MakeQuantity(matchedTrim, roundDown: true);
                        if (spotTrim.Value == perpTrim.Value
                            && IsValidOrderSize(pair.Spot.Instrument, spotTrim, pair.Spot.LastClose)
                            && IsValidOrderSize(pair.Perp.Instrument, perpTrim, pair.Perp.LastClose))
                        {
                            SubmitPairOrders(pair, OrderSide.Sell, spotTrim, OrderSide.Buy, perpTrim, reduceOnly: true, "CARRY_TRIM");
                        }
                    }
                }
            }
        }

        // Refresh free margin after synchronous Pass-1 reductions.
        decimal freeQuote = account.BalanceFree(_settlementCurrency)?.Amount ?? 0m;
        decimal maxAdditionalGrossNotional = Math.Max(0m, freeQuote * Config.MaxMarginUtilization * Config.Leverage);

        // Pass 2: Pair-atomic fresh entries and scheduled matched additions (+Q Spot, -Q Perp).
        foreach (PairState pair in _pairs)
        {
            if (!pair.IsOpen || !IsPairSynced(pair))
            {
                continue;
            }

            if (pair.Spot.ActiveOrderId is not null || pair.Perp.ActiveOrderId is not null)
            {
                continue;
            }

            decimal spotPos = Portfolio.NetPosition(pair.Spot.MarketKey);
            decimal perpPos = Portfolio.NetPosition(pair.Perp.MarketKey);
            decimal targetSingleWeight = targetSingleLegWeights[pair.PairConfig.Name];
            if (targetSingleWeight <= 0m)
            {
                continue;
            }

            bool isFreshEntry = spotPos == 0m && perpPos == 0m;
            bool isOrphan = (spotPos == 0m) != (perpPos == 0m);
            if (isOrphan)
            {
                // Safety: flatten an unexpected single-leg orphan rather than leaving directional risk.
                if (spotPos != 0m) { SubmitReduceClose(pair.Spot, spotPos, "CARRY_ORPHAN_FLATTEN", pair.PairConfig.Name); }
                if (perpPos != 0m) { SubmitReduceClose(pair.Perp, perpPos, "CARRY_ORPHAN_FLATTEN", pair.PairConfig.Name); }
                pair.IsOpen = false;
                pair.EntryBasis = 0m;
                pair.BarsHeld = 0;
                continue;
            }

            decimal refPx = Math.Max(pair.Spot.LastClose, pair.Perp.LastClose);
            decimal currentSingleWeight = (Math.Min(Math.Max(0m, spotPos), Math.Max(0m, -perpPos)) * refPx) / equity;
            decimal deltaWeight = targetSingleWeight - currentSingleWeight;

            if (!isFreshEntry)
            {
                if ((!scheduledRebalance && !anyTransition) || deltaWeight < Config.RebalanceDeadband)
                {
                    continue;
                }
            }

            decimal desiredSingleNotional = deltaWeight * equity;
            decimal affordableSingleNotional = (maxAdditionalGrossNotional / 2m) / (1m + Config.FeeReserveRatio);
            decimal singleNotional = Math.Min(desiredSingleNotional, affordableSingleNotional);

            decimal matchedQty = CashCarryMath.ComputeMatchedBaseQuantity(
                singleNotional,
                refPx,
                pair.Spot.Instrument!.SizeIncrement.Value,
                pair.Perp.Instrument!.SizeIncrement.Value);

            Quantity qtySpot = pair.Spot.Instrument.MakeQuantity(matchedQty, roundDown: true);
            Quantity qtyPerp = pair.Perp.Instrument.MakeQuantity(matchedQty, roundDown: true);

            // Strictly atomic: BOTH Spot Buy and Perp Sell must have exact equal base quantity and pass all venue size filters.
            if (matchedQty <= 0m
                || qtySpot.Value != qtyPerp.Value
                || !IsValidOrderSize(pair.Spot.Instrument, qtySpot, pair.Spot.LastClose)
                || !IsValidOrderSize(pair.Perp.Instrument, qtyPerp, pair.Perp.LastClose))
            {
                if (isFreshEntry)
                {
                    pair.IsOpen = false;
                    pair.EntryBasis = 0m;
                    pair.BarsHeld = 0;
                }

                continue;
            }

            string tag = isFreshEntry ? "CARRY_ENTER" : "CARRY_ADD";
            SubmitPairOrders(pair, OrderSide.Buy, qtySpot, OrderSide.Sell, qtyPerp, reduceOnly: false, tag);

            decimal grossSpent = ((qtySpot.Value * pair.Spot.LastClose) + (qtyPerp.Value * pair.Perp.LastClose)) * (1m + Config.FeeReserveRatio);
            maxAdditionalGrossNotional = Math.Max(0m, maxAdditionalGrossNotional - grossSpent);
        }
    }

    private bool IsPairSynced(PairState pair) =>
        _seenAtCurrentTimestamp.Contains(pair.Spot.MarketKey)
        && _seenAtCurrentTimestamp.Contains(pair.Perp.MarketKey)
        && pair.Spot.Instrument is not null
        && pair.Perp.Instrument is not null
        && pair.Spot.LastClose > 0m
        && pair.Perp.LastClose > 0m;

    private void SubmitPairOrders(
        PairState pair,
        OrderSide spotSide,
        Quantity spotQty,
        OrderSide perpSide,
        Quantity perpQty,
        bool reduceOnly,
        string tag)
    {
        LimitOrder spotOrder = OrderFactory.Limit(
            pair.Spot.MarketKey,
            spotSide,
            spotQty,
            pair.Spot.Instrument!.MakePrice(pair.Spot.LastClose),
            TimeInForce.Gtc,
            reduceOnly: reduceOnly,
            tags: [tag, pair.PairConfig.Name]);

        LimitOrder perpOrder = OrderFactory.Limit(
            pair.Perp.MarketKey,
            perpSide,
            perpQty,
            pair.Perp.Instrument!.MakePrice(pair.Perp.LastClose),
            TimeInForce.Gtc,
            reduceOnly: reduceOnly,
            tags: [tag, pair.PairConfig.Name]);

        pair.Spot.ActiveOrderId = spotOrder.ClientOrderId;
        pair.Perp.ActiveOrderId = perpOrder.ClientOrderId;
        SubmitOrder(spotOrder);
        SubmitOrder(perpOrder);
    }

    private void SubmitReduceClose(LegState leg, decimal signedPos, string tag, string pairName)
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
        LimitOrder order = OrderFactory.Limit(
            leg.MarketKey,
            side,
            closeQty,
            leg.Instrument.MakePrice(leg.LastClose),
            TimeInForce.Gtc,
            reduceOnly: true,
            tags: [tag, pairName]);
        leg.ActiveOrderId = order.ClientOrderId;
        SubmitOrder(order);
    }

    private void SubmitReducePartial(LegState leg, decimal qty, OrderSide side, string tag, string pairName)
    {
        if (leg.Instrument is null || qty <= 0m)
        {
            return;
        }

        Quantity rounded = leg.Instrument.MakeQuantity(qty, roundDown: true);
        if (!IsValidOrderSize(leg.Instrument, rounded, leg.LastClose))
        {
            return;
        }

        LimitOrder order = OrderFactory.Limit(
            leg.MarketKey,
            side,
            rounded,
            leg.Instrument.MakePrice(leg.LastClose),
            TimeInForce.Gtc,
            reduceOnly: true,
            tags: [tag, pairName]);
        leg.ActiveOrderId = order.ClientOrderId;
        SubmitOrder(order);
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

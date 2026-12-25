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

namespace Newgodev.Strategies.SpotCoreCrisisHedge;

public sealed record SpotCoreAssetConfig
{
    public required string Name { get; init; }

    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public decimal BenchmarkWeight { get; init; }
}

public sealed record SpotCoreCrisisHedgeConfig : StrategyConfig
{
    public required Venue SpotVenue { get; init; }

    public required Venue PerpVenue { get; init; }

    public required IReadOnlyList<SpotCoreAssetConfig> SpotAssets { get; init; }

    public required MarketKey BtcPerpMarketKey { get; init; }

    public required CandleSeries BtcPerpCandleSeries { get; init; }

    public required MarketKey EthPerpMarketKey { get; init; }

    public required CandleSeries EthPerpCandleSeries { get; init; }

    public string SettlementCurrency { get; init; } = "USDT";

    public int FastVolWindowBars { get; init; } = 30;

    public int SlowVolWindowBars { get; init; } = 180;

    public int CorrelationWindowBars { get; init; } = 60;

    public int BetaWindowBars { get; init; } = 180;

    public int ShortTrendBars { get; init; } = 84;

    public int LongTrendBars { get; init; } = 210;

    public decimal BarsPerYear { get; init; } = 2190m;

    public decimal ParkinsonVolWeight { get; init; } = 0.50m;

    public decimal TrendEntryZ { get; init; } = 0.40m;

    public decimal TrendFullZ { get; init; } = 1.40m;

    public decimal TrendExitZ { get; init; } = 0.05m;

    public decimal TargetSpotAssetAnnVol { get; init; } = 0.16m;

    public decimal MaxSingleSpotWeight { get; init; } = 0.25m;

    public decimal MaxTotalSpotWeight { get; init; } = 0.60m;

    public decimal MinBeta { get; init; } = 0.50m;

    public decimal MaxBeta { get; init; } = 2.00m;

    public decimal VolStressStart { get; init; } = 1.20m;

    public decimal VolStressFull { get; init; } = 1.70m;

    public decimal CorrStressStart { get; init; } = 0.72m;

    public decimal CorrStressFull { get; init; } = 0.88m;

    public decimal CrisisLatchEnter { get; init; } = 0.85m;

    public decimal CrisisLatchExit { get; init; } = 0.40m;

    public int FundingEmaPeriod { get; init; } = 21;

    public int FundingHistoryWindow { get; init; } = 60;

    public int MinFundingSamples { get; init; } = 6;

    public decimal CarryMinFunding8h { get; init; } = 0.00008m;

    public decimal CarryFullFunding8h { get; init; } = 0.00025m;

    public decimal CarryHedgeMin { get; init; } = 0.20m;

    public decimal CarryHedgeMax { get; init; } = 0.40m;

    public decimal StressHedgeMaxRatio { get; init; } = 1.00m;

    public decimal CrisisAlphaTrendThreshold { get; init; } = -0.55m;

    public decimal TargetCrisisAnnVol { get; init; } = 0.10m;

    public decimal MinCrisisShortWeight { get; init; } = 0.10m;

    public decimal MaxCrisisShortWeight { get; init; } = 0.25m;

    public decimal MaxShortAdverseFunding8h { get; init; } = 0.00025m;

    public decimal EmergencyShortFunding8h { get; init; } = 0.00050m;

    public decimal BaseBtcHedgeShare { get; init; } = 0.60m;

    public decimal MaxFundingTiltShare { get; init; } = 0.15m;

    public decimal FundingTiltScale { get; init; } = 500m;

    public decimal MaxTotalPerpShortWeight { get; init; } = 0.65m;

    public decimal MaxPerpNotionalToWalletRatio { get; init; } = 1.25m;

    public decimal MinPerpEquityBuffer { get; init; } = 0.55m;

    public int RebalanceIntervalBars { get; init; } = 24;

    public int RebalancePhaseOffset { get; init; } = 0;

    public decimal SpotDeadband { get; init; } = 0.06m;

    public decimal PerpDeadband { get; init; } = 0.05m;

    public decimal CrisisImmediateStressTrigger { get; init; } = 0.60m;

    public decimal EmergencyCollarPct { get; init; } = 0.003m;

    public decimal SoftDrawdownLimit { get; init; } = 0.06m;

    public decimal HardDrawdownLimit { get; init; } = 0.12m;

    public decimal RecoveryDrawdownLimit { get; init; } = 0.03m;

    public decimal DefensiveFloorScale { get; init; } = 0.40m;

    public decimal MaxMarginUtilization { get; init; } = 0.80m;

    public decimal Leverage { get; init; } = 2.0m;

    public decimal MinOrderNotionalQuote { get; init; } = 25m;

    public decimal SpotFeeReserveRatio { get; init; } = 0.0020m;

    public decimal PerpFeeReserveRatio { get; init; } = 0.0010m;
}

/// <summary>
/// Dual-venue Dynamic Spot-Core + Perpetual Crisis-Alpha &amp; Volatility/Correlation Beta Hedger.
/// Runs an unleveraged 4-major Spot trend core on BINANCE Cash paired with an isolated BTC/ETH USD-M
/// perpetual hedge and crisis-alpha sleeve on BINANCEUSDM Margin with real 8-hour funding settlements.
/// 100% System.Decimal math, stream-order invariant timestamp barrier, isolated margin-wallet liquidation
/// shield, and complete OnSave/OnLoad/OnReset state persistence.
/// </summary>
public sealed class SpotCoreCrisisHedgeStrategy : Strategy<SpotCoreCrisisHedgeConfig>
{
    private const string StateKey = "spot_core_crisis_hedge_state_v1";

    private sealed class SpotState
    {
        public required SpotCoreAssetConfig Asset { get; init; }

        public Instrument? Instrument { get; set; }

        public List<decimal> LogCloses { get; } = new();

        public List<decimal> LogRanges { get; } = new();

        public decimal LastClose { get; set; }

        public decimal LastHigh { get; set; }

        public decimal LastLow { get; set; }

        public ClientOrderId? ActiveOrderId { get; set; }
    }

    private sealed class PerpState
    {
        public required MarketKey MarketKey { get; init; }

        public required CandleSeries CandleSeries { get; init; }

        public Instrument? Instrument { get; set; }

        public List<decimal> FundingHistory { get; } = new();

        public decimal? FundingEma { get; set; }

        public decimal LastFundingRate { get; set; }

        public int FundingUpdateCount { get; set; }

        public decimal LastClose { get; set; }

        public ClientOrderId? ActiveOrderId { get; set; }
    }

    private sealed class PersistedState
    {
        public decimal HighWaterMark { get; set; }

        public bool DrawdownBrakeLatched { get; set; }

        public bool CrisisStressLatched { get; set; }

        public int BarStepsElapsed { get; set; }

        public decimal LastTargetHedgeRatio { get; set; }

        public int LastRegime { get; set; }

        public Dictionary<string, PersistedSpotState> Spots { get; set; } = new(StringComparer.Ordinal);

        public Dictionary<string, PersistedPerpState> Perps { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class PersistedSpotState
    {
        public List<decimal> LogCloses { get; set; } = new();

        public List<decimal> LogRanges { get; set; } = new();

        public decimal LastClose { get; set; }

        public decimal LastHigh { get; set; }

        public decimal LastLow { get; set; }

        public string? ActiveOrderId { get; set; }
    }

    private sealed class PersistedPerpState
    {
        public List<decimal> FundingHistory { get; set; } = new();

        public decimal? FundingEma { get; set; }

        public decimal LastFundingRate { get; set; }

        public int FundingUpdateCount { get; set; }

        public decimal LastClose { get; set; }

        public string? ActiveOrderId { get; set; }
    }

    private readonly Dictionary<MarketKey, SpotState> _spots = new();
    private readonly List<MarketKey> _spotKeys = new();
    private readonly Dictionary<MarketKey, PerpState> _perps = new();
    private readonly List<MarketKey> _perpKeys = new();
    private readonly List<MarketKey> _allKeys = new();
    private readonly HashSet<MarketKey> _seenAtCurrentTimestamp = new();
    private readonly Currency _settlementCurrency;
    private readonly CrisisHedgeRules _rules;
    private readonly bool _isUnifiedVenue;
    private readonly int _maxHistoryBuffer;
    private UnixNanos _pendingTimestamp;
    private decimal _highWaterMark;
    private bool _drawdownBrakeLatched;
    private bool _crisisStressLatched;
    private int _barStepsElapsed;
    private decimal _lastTargetHedgeRatio;
    private HedgeRegime _lastRegime;

    public SpotCoreCrisisHedgeStrategy(SpotCoreCrisisHedgeConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        ValidateConfig(config);

        _settlementCurrency = Currency.FromCode(config.SettlementCurrency);
        _isUnifiedVenue = config.SpotVenue == config.PerpVenue;
        _maxHistoryBuffer = Math.Max(
            Math.Max(config.SlowVolWindowBars, config.LongTrendBars),
            Math.Max(config.CorrelationWindowBars, config.BetaWindowBars)) + 1;

        _rules = new CrisisHedgeRules
        {
            TrendEntryZ = config.TrendEntryZ,
            TrendFullZ = config.TrendFullZ,
            TrendExitZ = config.TrendExitZ,
            TargetSpotAssetAnnVol = config.TargetSpotAssetAnnVol,
            MaxSingleSpotWeight = config.MaxSingleSpotWeight,
            MaxTotalSpotWeight = config.MaxTotalSpotWeight,
            VolStressStart = config.VolStressStart,
            VolStressFull = config.VolStressFull,
            CorrStressStart = config.CorrStressStart,
            CorrStressFull = config.CorrStressFull,
            CrisisLatchEnter = config.CrisisLatchEnter,
            CrisisLatchExit = config.CrisisLatchExit,
            CarryMinFunding8h = config.CarryMinFunding8h,
            CarryFullFunding8h = config.CarryFullFunding8h,
            CarryHedgeMin = config.CarryHedgeMin,
            CarryHedgeMax = config.CarryHedgeMax,
            StressHedgeMaxRatio = config.StressHedgeMaxRatio,
            CrisisAlphaTrendThreshold = config.CrisisAlphaTrendThreshold,
            TargetCrisisAnnVol = config.TargetCrisisAnnVol,
            MinCrisisShortWeight = config.MinCrisisShortWeight,
            MaxCrisisShortWeight = config.MaxCrisisShortWeight,
            MaxShortAdverseFunding8h = config.MaxShortAdverseFunding8h,
            EmergencyShortFunding8h = config.EmergencyShortFunding8h,
            BaseBtcHedgeShare = config.BaseBtcHedgeShare,
            MaxFundingTiltShare = config.MaxFundingTiltShare,
            FundingTiltScale = config.FundingTiltScale,
            MaxTotalPerpShortWeight = config.MaxTotalPerpShortWeight,
        };

        foreach (SpotCoreAssetConfig asset in config.SpotAssets.OrderBy(a => a.MarketKey.Value, StringComparer.Ordinal))
        {
            if (_spots.ContainsKey(asset.MarketKey))
            {
                throw new ArgumentException($"Duplicate Spot MarketKey '{asset.MarketKey}'.", nameof(config));
            }

            _spots.Add(asset.MarketKey, new SpotState { Asset = asset });
            _spotKeys.Add(asset.MarketKey);
            _allKeys.Add(asset.MarketKey);
        }

        if (config.BtcPerpMarketKey == config.EthPerpMarketKey)
        {
            throw new ArgumentException("BTC and ETH perpetual MarketKeys must be distinct.", nameof(config));
        }

        if (_spots.ContainsKey(config.BtcPerpMarketKey) || _spots.ContainsKey(config.EthPerpMarketKey))
        {
            throw new ArgumentException("Perpetual MarketKeys must not collide with Spot MarketKeys.", nameof(config));
        }

        PerpState[] perpEntries =
        [
            new PerpState { MarketKey = config.BtcPerpMarketKey, CandleSeries = config.BtcPerpCandleSeries },
            new PerpState { MarketKey = config.EthPerpMarketKey, CandleSeries = config.EthPerpCandleSeries },
        ];

        foreach (PerpState p in perpEntries.OrderBy(x => x.MarketKey.Value, StringComparer.Ordinal))
        {
            _perps.Add(p.MarketKey, p);
            _perpKeys.Add(p.MarketKey);
            _allKeys.Add(p.MarketKey);
        }

        _allKeys.Sort((a, b) => string.Compare(a.Value, b.Value, StringComparison.Ordinal));
    }

    internal decimal HighWaterMark => _highWaterMark;

    internal bool DrawdownBrakeLatched => _drawdownBrakeLatched;

    internal bool CrisisStressLatched => _crisisStressLatched;

    internal int BarStepsElapsed => _barStepsElapsed;

    internal HedgeRegime LastRegime => _lastRegime;

    internal int TotalFundingUpdatesObserved => _perps.Values.Sum(p => p.FundingUpdateCount);

    internal decimal? FundingEmaOf(MarketKey key) => _perps.TryGetValue(key, out PerpState? p) ? p.FundingEma : null;

    internal int SpotHistoryCountOf(MarketKey key) => _spots.TryGetValue(key, out SpotState? s) ? s.LogCloses.Count : 0;

    private static void ValidateConfig(SpotCoreCrisisHedgeConfig c)
    {
        if (c.SpotAssets is null || c.SpotAssets.Count < 2)
        {
            throw new ArgumentException("At least two Spot assets must be configured.", nameof(c));
        }

        decimal benchSum = c.SpotAssets.Sum(a => a.BenchmarkWeight);
        if (benchSum <= 0m || c.SpotAssets.Any(a => a.BenchmarkWeight < 0m))
        {
            throw new ArgumentOutOfRangeException(nameof(c), "Spot benchmark weights must be non-negative with positive sum.");
        }

        if (c.FastVolWindowBars < 2 || c.SlowVolWindowBars <= c.FastVolWindowBars || c.CorrelationWindowBars < 4 || c.BetaWindowBars < 4)
        {
            throw new ArgumentOutOfRangeException(nameof(c), "Volatility, correlation, and beta windows must be valid.");
        }

        if (c.ShortTrendBars < 1 || c.LongTrendBars <= c.ShortTrendBars || c.BarsPerYear <= 0m || c.ParkinsonVolWeight < 0m || c.ParkinsonVolWeight > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(c), "Trend windows, BarsPerYear, and ParkinsonVolWeight must be valid.");
        }

        if (c.TrendExitZ < 0m || c.TrendEntryZ <= c.TrendExitZ || c.TrendFullZ <= c.TrendEntryZ)
        {
            throw new ArgumentOutOfRangeException(nameof(c), "Trend thresholds must satisfy 0 <= Exit < Entry < Full.");
        }

        if (c.TargetSpotAssetAnnVol <= 0m || c.MaxSingleSpotWeight <= 0m || c.MaxTotalSpotWeight <= 0m || c.MinBeta <= 0m || c.MaxBeta < c.MinBeta)
        {
            throw new ArgumentOutOfRangeException(nameof(c), "Spot targets and beta bounds must be positive and ordered.");
        }

        if (c.VolStressStart <= 0m || c.VolStressFull <= c.VolStressStart || c.CorrStressFull <= c.CorrStressStart || c.CrisisLatchExit >= c.CrisisLatchEnter)
        {
            throw new ArgumentOutOfRangeException(nameof(c), "Systemic stress thresholds and crisis latch bounds must be properly ordered.");
        }

        if (c.FundingEmaPeriod < 1 || c.FundingHistoryWindow < 2 || c.MinFundingSamples < 0 || c.CarryFullFunding8h <= c.CarryMinFunding8h || c.CarryHedgeMin < 0m || c.CarryHedgeMax < c.CarryHedgeMin)
        {
            throw new ArgumentOutOfRangeException(nameof(c), "Funding and carry-overlay parameters must be valid.");
        }

        if (c.StressHedgeMaxRatio < 0m || c.MaxCrisisShortWeight < 0m || c.MinCrisisShortWeight < 0m || c.MaxCrisisShortWeight < c.MinCrisisShortWeight || c.TargetCrisisAnnVol <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(c), "Stress hedge and crisis-alpha parameters must be valid.");
        }

        if (c.MaxTotalPerpShortWeight < 0m || c.MaxPerpNotionalToWalletRatio <= 0m || c.MinPerpEquityBuffer <= 0m || c.BaseBtcHedgeShare <= 0m || c.BaseBtcHedgeShare >= 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(c), "Perp hedge caps, isolated wallet ratios, and BTC share must be valid.");
        }

        if (c.RebalanceIntervalBars < 1 || c.RebalancePhaseOffset < 0 || c.RebalancePhaseOffset >= c.RebalanceIntervalBars || c.SpotDeadband < 0m || c.PerpDeadband < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(c), "Rebalance cadence, phase offset, and deadbands must be valid.");
        }

        if (c.SoftDrawdownLimit < 0m || c.HardDrawdownLimit <= c.SoftDrawdownLimit || c.RecoveryDrawdownLimit > c.SoftDrawdownLimit || c.DefensiveFloorScale <= 0m || c.DefensiveFloorScale > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(c), "Drawdown brake bounds must be properly ordered.");
        }

        if (c.Leverage <= 0m || c.MaxMarginUtilization <= 0m || c.MaxMarginUtilization > 1m || c.MinOrderNotionalQuote < 0m || c.SpotFeeReserveRatio < 0m || c.PerpFeeReserveRatio < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(c), "Leverage, margin utilization, and fee reserve parameters must be valid.");
        }
    }

    protected override void OnStart()
    {
        foreach (MarketKey key in _spotKeys)
        {
            SpotState s = _spots[key];
            s.Instrument = Cache.Instrument(key);
            if (s.Instrument is null)
            {
                Log.LogError("Spot instrument {MarketKey} not found in cache.", key);
                continue;
            }

            SubscribeBars(s.Asset.CandleSeries);
        }

        foreach (MarketKey key in _perpKeys)
        {
            PerpState p = _perps[key];
            p.Instrument = Cache.Instrument(key);
            if (p.Instrument is null)
            {
                Log.LogError("Perpetual instrument {MarketKey} not found in cache.", key);
                continue;
            }

            SubscribeBars(p.CandleSeries);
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
        _crisisStressLatched = false;
        _barStepsElapsed = 0;
        _lastTargetHedgeRatio = 0m;
        _lastRegime = HedgeRegime.CalmUnhedged;

        foreach (SpotState s in _spots.Values)
        {
            s.LogCloses.Clear();
            s.LogRanges.Clear();
            s.LastClose = 0m;
            s.LastHigh = 0m;
            s.LastLow = 0m;
            s.ActiveOrderId = null;
        }

        foreach (PerpState p in _perps.Values)
        {
            p.FundingHistory.Clear();
            p.FundingEma = null;
            p.LastFundingRate = 0m;
            p.FundingUpdateCount = 0;
            p.LastClose = 0m;
            p.ActiveOrderId = null;
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        PersistedState payload = new()
        {
            HighWaterMark = _highWaterMark,
            DrawdownBrakeLatched = _drawdownBrakeLatched,
            CrisisStressLatched = _crisisStressLatched,
            BarStepsElapsed = _barStepsElapsed,
            LastTargetHedgeRatio = _lastTargetHedgeRatio,
            LastRegime = (int)_lastRegime,
        };

        foreach (MarketKey key in _spotKeys)
        {
            SpotState s = _spots[key];
            payload.Spots[key.Value] = new PersistedSpotState
            {
                LogCloses = new List<decimal>(s.LogCloses),
                LogRanges = new List<decimal>(s.LogRanges),
                LastClose = s.LastClose,
                LastHigh = s.LastHigh,
                LastLow = s.LastLow,
                ActiveOrderId = s.ActiveOrderId?.Value,
            };
        }

        foreach (MarketKey key in _perpKeys)
        {
            PerpState p = _perps[key];
            payload.Perps[key.Value] = new PersistedPerpState
            {
                FundingHistory = new List<decimal>(p.FundingHistory),
                FundingEma = p.FundingEma,
                LastFundingRate = p.LastFundingRate,
                FundingUpdateCount = p.FundingUpdateCount,
                LastClose = p.LastClose,
                ActiveOrderId = p.ActiveOrderId?.Value,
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
        _crisisStressLatched = restored.CrisisStressLatched;
        _barStepsElapsed = restored.BarStepsElapsed;
        _lastTargetHedgeRatio = restored.LastTargetHedgeRatio;
        _lastRegime = (HedgeRegime)restored.LastRegime;

        foreach (MarketKey key in _spotKeys)
        {
            if (!restored.Spots.TryGetValue(key.Value, out PersistedSpotState? saved))
            {
                continue;
            }

            SpotState s = _spots[key];
            s.LogCloses.Clear();
            s.LogCloses.AddRange(saved.LogCloses);
            s.LogRanges.Clear();
            s.LogRanges.AddRange(saved.LogRanges);
            s.LastClose = saved.LastClose;
            s.LastHigh = saved.LastHigh;
            s.LastLow = saved.LastLow;
            s.ActiveOrderId = string.IsNullOrWhiteSpace(saved.ActiveOrderId) ? null : new ClientOrderId(saved.ActiveOrderId);
        }

        foreach (MarketKey key in _perpKeys)
        {
            if (!restored.Perps.TryGetValue(key.Value, out PersistedPerpState? saved))
            {
                continue;
            }

            PerpState p = _perps[key];
            p.FundingHistory.Clear();
            p.FundingHistory.AddRange(saved.FundingHistory);
            p.FundingEma = saved.FundingEma;
            p.LastFundingRate = saved.LastFundingRate;
            p.FundingUpdateCount = saved.FundingUpdateCount;
            p.LastClose = saved.LastClose;
            p.ActiveOrderId = string.IsNullOrWhiteSpace(saved.ActiveOrderId) ? null : new ClientOrderId(saved.ActiveOrderId);
        }
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (!_perps.TryGetValue(update.MarketKey, out PerpState? p))
        {
            return;
        }

        p.LastFundingRate = update.Rate;
        p.FundingEma = CrisisHedgeMath.UpdateEma(p.FundingEma, update.Rate, Config.FundingEmaPeriod);
        p.FundingHistory.Add(update.Rate);
        if (p.FundingHistory.Count > Config.FundingHistoryWindow)
        {
            p.FundingHistory.RemoveAt(0);
        }

        p.FundingUpdateCount++;
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision)
        {
            return;
        }

        MarketKey key = bar.CandleSeries.MarketKey;
        bool isSpot = _spots.TryGetValue(key, out SpotState? spot);
        bool isPerp = !isSpot && _perps.TryGetValue(key, out PerpState? perp);
        if (!isSpot && !isPerp)
        {
            return;
        }

        if (isSpot && spot!.Instrument is null)
        {
            return;
        }

        if (isPerp && _perps[key].Instrument is null)
        {
            return;
        }

        if (_seenAtCurrentTimestamp.Count > 0 && bar.EventTime != _pendingTimestamp)
        {
            EvaluatePortfolioStep();
            _seenAtCurrentTimestamp.Clear();
        }

        _pendingTimestamp = bar.EventTime;
        if (isSpot)
        {
            spot!.LastClose = bar.Close.Value;
            spot.LastHigh = bar.High.Value;
            spot.LastLow = bar.Low.Value;
        }
        else
        {
            _perps[key].LastClose = bar.Close.Value;
        }

        _seenAtCurrentTimestamp.Add(key);
        if (_seenAtCurrentTimestamp.Count == _allKeys.Count)
        {
            EvaluatePortfolioStep();
            _seenAtCurrentTimestamp.Clear();
        }
    }

    private decimal ComputeSpotWalletEquity(Account spotAccount)
    {
        if (spotAccount.Type == AccountType.Cash)
        {
            decimal cash = spotAccount.BalanceTotal(_settlementCurrency)?.Amount
                ?? spotAccount.BalanceFree(_settlementCurrency)?.Amount
                ?? 0m;
            decimal holdingsValue = 0m;
            foreach (MarketKey key in _spotKeys)
            {
                SpotState s = _spots[key];
                if (s.Instrument is null || s.LastClose <= 0m)
                {
                    continue;
                }

                decimal baseHeld = s.Instrument.BaseCurrency is { } baseCcy
                    ? (spotAccount.BalanceTotal(baseCcy)?.Amount ?? Math.Max(0m, Portfolio.NetPosition(key)))
                    : Math.Max(0m, Portfolio.NetPosition(key));
                if (baseHeld > 0m)
                {
                    holdingsValue += baseHeld * s.LastClose;
                }
            }

            return cash + holdingsValue;
        }

        return ComputeMarginAccountEquity(spotAccount, includeSpots: true, includePerps: _isUnifiedVenue);
    }

    private decimal ComputeMarginAccountEquity(Account marginAccount, bool includeSpots, bool includePerps)
    {
        decimal wallet = marginAccount.BalanceTotal(_settlementCurrency)?.Amount
            ?? marginAccount.BalanceFree(_settlementCurrency)?.Amount
            ?? 0m;

        decimal unrealized = 0m;
        if (includeSpots)
        {
            foreach (MarketKey key in _spotKeys)
            {
                SpotState s = _spots[key];
                if (s.Instrument is null || s.LastClose <= 0m)
                {
                    continue;
                }

                foreach (Position pos in Cache.PositionsOpen(marketKey: key, strategyId: StrategyId))
                {
                    if (pos.SignedQuantity != 0m)
                    {
                        unrealized += (s.LastClose - pos.AvgPxOpen) * pos.SignedQuantity * s.Instrument.Multiplier.Value;
                    }
                }
            }
        }

        if (includePerps)
        {
            foreach (MarketKey key in _perpKeys)
            {
                PerpState p = _perps[key];
                if (p.Instrument is null || p.LastClose <= 0m)
                {
                    continue;
                }

                foreach (Position pos in Cache.PositionsOpen(marketKey: key, strategyId: StrategyId))
                {
                    if (pos.SignedQuantity != 0m)
                    {
                        unrealized += (p.LastClose - pos.AvgPxOpen) * pos.SignedQuantity * p.Instrument.Multiplier.Value;
                    }
                }
            }
        }

        return wallet + unrealized;
    }

    private bool HasOpenOrders()
    {
        foreach (SpotState s in _spots.Values)
        {
            if (s.ActiveOrderId is { } id)
            {
                Order? o = Cache.Order(id);
                if (o is { IsClosed: false }) { return true; }
                s.ActiveOrderId = null;
            }
        }

        foreach (PerpState p in _perps.Values)
        {
            if (p.ActiveOrderId is { } id)
            {
                Order? o = Cache.Order(id);
                if (o is { IsClosed: false }) { return true; }
                p.ActiveOrderId = null;
            }
        }

        return false;
    }

    private void CancelSpotOrder(SpotState s)
    {
        if (s.ActiveOrderId is not { } orderId) { return; }
        Order? order = Cache.Order(orderId);
        if (order is { IsClosed: false } && order.Status != OrderStatus.PendingCancel)
        {
            CancelOrder(order);
        }

        s.ActiveOrderId = null;
    }

    private void CancelPerpOrder(PerpState p)
    {
        if (p.ActiveOrderId is not { } orderId) { return; }
        Order? order = Cache.Order(orderId);
        if (order is { IsClosed: false } && order.Status != OrderStatus.PendingCancel)
        {
            CancelOrder(order);
        }

        p.ActiveOrderId = null;
    }

    private void EvaluatePortfolioStep()
    {
        // 1. Always update Spot rolling log-close and log-range buffers before gating.
        foreach (MarketKey key in _spotKeys)
        {
            if (!_seenAtCurrentTimestamp.Contains(key))
            {
                continue;
            }

            SpotState s = _spots[key];
            if (s.LastClose > 0m)
            {
                s.LogCloses.Add(CrisisHedgeMath.ComputeDecimalLn(s.LastClose));
                s.LogRanges.Add(CrisisHedgeMath.ComputeSafeLogRange(s.LastHigh, s.LastLow));
                if (s.LogCloses.Count > _maxHistoryBuffer)
                {
                    s.LogCloses.RemoveAt(0);
                    s.LogRanges.RemoveAt(0);
                }
            }
        }

        // Wait until both perpetual streams have produced valid quotes (cleanly ignores pre-perp spot history).
        foreach (MarketKey pKey in _perpKeys)
        {
            if (_perps[pKey].LastClose <= 0m || _perps[pKey].Instrument is null)
            {
                return;
            }
        }

        Account? spotAccount = Portfolio.Account(Config.SpotVenue);
        Account? perpAccount = Portfolio.Account(Config.PerpVenue);
        if (spotAccount is null || perpAccount is null)
        {
            return;
        }

        decimal spotEquity = ComputeSpotWalletEquity(spotAccount);
        decimal perpEquity = _isUnifiedVenue
            ? spotEquity
            : ComputeMarginAccountEquity(perpAccount, includeSpots: false, includePerps: true);
        decimal totalEquity = _isUnifiedVenue ? spotEquity : (spotEquity + perpEquity);
        if (totalEquity <= 0m)
        {
            return;
        }

        // 2. Evaluate portfolio drawdown brake.
        DrawdownBrakeResult ddResult = CrisisHedgeMath.EvaluateDrawdownBrake(
            totalEquity,
            _highWaterMark,
            _drawdownBrakeLatched,
            Config.SoftDrawdownLimit,
            Config.HardDrawdownLimit,
            Config.RecoveryDrawdownLimit,
            Config.DefensiveFloorScale);

        _highWaterMark = ddResult.HighWaterMark;
        _drawdownBrakeLatched = ddResult.DefensiveMode;

        // 3. Compute Spot asset metrics, 6-pair correlation absorption, systemic stress, and OLS betas.
        Dictionary<MarketKey, SpotAssetMetrics> metricsMap = new(_spotKeys.Count);
        List<decimal> readyVolRatios = new(_spotKeys.Count);
        List<IReadOnlyList<decimal>> corrSeries = new(_spotKeys.Count);
        List<(IReadOnlyList<decimal> LogCloses, decimal Weight)> benchComponents = new(_spotKeys.Count);

        foreach (MarketKey key in _spotKeys)
        {
            SpotState s = _spots[key];
            SpotAssetMetrics m = CrisisHedgeMath.ComputeSpotAssetMetrics(
                s.LogCloses,
                s.LogRanges,
                Config.FastVolWindowBars,
                Config.SlowVolWindowBars,
                Config.ShortTrendBars,
                Config.LongTrendBars,
                Config.BarsPerYear,
                Config.ParkinsonVolWeight);
            metricsMap[key] = m;
            if (m.IsValid)
            {
                readyVolRatios.Add(m.VolRatio);
            }

            corrSeries.Add(s.LogCloses);
            if (s.Asset.BenchmarkWeight > 0m)
            {
                benchComponents.Add((s.LogCloses, s.Asset.BenchmarkWeight));
            }
        }

        var (corrValid, avgCorr) = CrisisHedgeMath.ComputeAveragePairwiseCorrelation(corrSeries, Config.CorrelationWindowBars);
        bool prevCrisisLatched = _crisisStressLatched;
        SystemicStressResult stress = CrisisHedgeMath.EvaluateSystemicStress(
            readyVolRatios,
            corrValid,
            avgCorr,
            _crisisStressLatched,
            _rules);
        _crisisStressLatched = stress.CrisisLatched;

        decimal[]? benchReturns = CrisisHedgeMath.ComputeBenchmarkReturns(benchComponents, Config.BetaWindowBars);

        Dictionary<MarketKey, decimal> currentSpotWeights = new(_spotKeys.Count);
        List<SpotCoreSnapshot> spotSnapshots = new(_spotKeys.Count);

        decimal btcTrendZ = 0m;
        decimal ethTrendZ = 0m;
        decimal benchAnnVolSum = 0m;
        decimal benchWeightSum = 0m;

        foreach (MarketKey key in _spotKeys)
        {
            SpotState s = _spots[key];
            decimal qty = Math.Max(0m, Portfolio.NetPosition(key));
            decimal weight = s.LastClose > 0m ? (qty * s.LastClose) / totalEquity : 0m;
            currentSpotWeights[key] = weight;

            SpotAssetMetrics m = metricsMap[key];
            decimal beta = benchReturns is not null
                ? CrisisHedgeMath.ComputeRollingBeta(s.LogCloses, benchReturns, Config.MinBeta, Config.MaxBeta)
                : 1.0m;

            bool isReady = s.Instrument is not null && s.LastClose > 0m && m.IsValid;
            spotSnapshots.Add(new SpotCoreSnapshot(
                key,
                isReady,
                qty > 0m,
                s.LastClose,
                s.Asset.BenchmarkWeight,
                m,
                beta));

            if (string.Equals(s.Asset.Name, "BTC", StringComparison.OrdinalIgnoreCase) && m.IsValid)
            {
                btcTrendZ = m.CompositeTrendZ;
            }
            else if (string.Equals(s.Asset.Name, "ETH", StringComparison.OrdinalIgnoreCase) && m.IsValid)
            {
                ethTrendZ = m.CompositeTrendZ;
            }

            if (s.Asset.BenchmarkWeight > 0m && m.IsValid)
            {
                benchAnnVolSum += s.Asset.BenchmarkWeight * m.EffectiveAnnVol;
                benchWeightSum += s.Asset.BenchmarkWeight;
            }
        }

        decimal benchmarkAnnVol = benchWeightSum > 0m ? benchAnnVolSum / benchWeightSum : 0.60m;

        PerpState btcPerp = _perps[Config.BtcPerpMarketKey];
        PerpState ethPerp = _perps[Config.EthPerpMarketKey];
        bool btcFundingReady = btcPerp.FundingUpdateCount >= Config.MinFundingSamples && btcPerp.FundingEma.HasValue;
        bool ethFundingReady = ethPerp.FundingUpdateCount >= Config.MinFundingSamples && ethPerp.FundingEma.HasValue;

        decimal btcPerpSignedQty = Portfolio.NetPosition(Config.BtcPerpMarketKey);
        decimal ethPerpSignedQty = Portfolio.NetPosition(Config.EthPerpMarketKey);
        decimal openPerpNotional = (Math.Abs(btcPerpSignedQty) * btcPerp.LastClose) + (Math.Abs(ethPerpSignedQty) * ethPerp.LastClose);

        // 4. Determine scheduled rebalance vs every-bar crisis / margin-safety override.
        _barStepsElapsed++;
        bool scheduledRebalance = Config.RebalanceIntervalBars <= 1
            || ((_barStepsElapsed + Config.RebalancePhaseOffset) % Config.RebalanceIntervalBars) == 0;
        bool hasStaleOrders = HasOpenOrders();

        // Check isolated perp wallet margin health on every bar.
        bool marginTrimNeeded = !_isUnifiedVenue
            && openPerpNotional > 0m
            && (perpEquity <= 0m || (perpEquity / openPerpNotional) < Config.MinPerpEquityBuffer);

        PerpOverlayResult immediateOverlay = CrisisHedgeMath.ComputePerpOverlay(
            spotSnapshots,
            currentSpotWeights,
            stress,
            btcTrendZ,
            ethTrendZ,
            benchmarkAnnVol,
            btcPerp.FundingEma ?? 0m,
            btcFundingReady,
            ethPerp.FundingEma ?? 0m,
            ethFundingReady,
            ddResult.ExposureScale,
            _rules);

        bool crisisShift = stress.IsValid
            && (stress.CrisisLatched != prevCrisisLatched
                || (stress.StressScore >= Config.CrisisImmediateStressTrigger
                    && Math.Abs(immediateOverlay.EffectiveHedgeRatio - _lastTargetHedgeRatio) >= 0.15m));

        bool emergencyFundingExit = immediateOverlay.EmergencyShortFunding && openPerpNotional > 0m;

        if (!scheduledRebalance && !hasStaleOrders)
        {
            if (marginTrimNeeded || crisisShift || emergencyFundingExit)
            {
                ExecutePerpOverlay(
                    perpAccount,
                    perpEquity,
                    totalEquity,
                    openPerpNotional,
                    immediateOverlay,
                    useEmergencyCollar: marginTrimNeeded || emergencyFundingExit);
                _lastTargetHedgeRatio = immediateOverlay.EffectiveHedgeRatio;
                _lastRegime = immediateOverlay.Regime;
            }

            return;
        }

        // 5. Scheduled Rebalance: cancel stale orders, compute Spot Core weights, execute Spot Pass 1 & 2, then Perp Overlay.
        foreach (SpotState s in _spots.Values) { CancelSpotOrder(s); }
        foreach (PerpState p in _perps.Values) { CancelPerpOrder(p); }

        Dictionary<MarketKey, decimal> targetSpotWeights = CrisisHedgeMath.ComputeSpotCoreWeights(
            spotSnapshots,
            ddResult.ExposureScale,
            _rules);

        ExecuteSpotCore(spotAccount, totalEquity, currentSpotWeights, targetSpotWeights);

        // Compute Perp overlay against target Spot core so hedge tracks updated Spot beta seamlessly.
        PerpOverlayResult scheduledOverlay = CrisisHedgeMath.ComputePerpOverlay(
            spotSnapshots,
            targetSpotWeights,
            stress,
            btcTrendZ,
            ethTrendZ,
            benchmarkAnnVol,
            btcPerp.FundingEma ?? 0m,
            btcFundingReady,
            ethPerp.FundingEma ?? 0m,
            ethFundingReady,
            ddResult.ExposureScale,
            _rules);

        ExecutePerpOverlay(
            perpAccount,
            perpEquity,
            totalEquity,
            openPerpNotional,
            scheduledOverlay,
            useEmergencyCollar: marginTrimNeeded || scheduledOverlay.EmergencyShortFunding);

        _lastTargetHedgeRatio = scheduledOverlay.EffectiveHedgeRatio;
        _lastRegime = scheduledOverlay.Regime;
    }

    private void ExecuteSpotCore(
        Account spotAccount,
        decimal totalEquity,
        IReadOnlyDictionary<MarketKey, decimal> currentWeights,
        IReadOnlyDictionary<MarketKey, decimal> targetWeights)
    {
        // Pass 1: Spot sells and trims first to release USDT cash synchronously.
        foreach (MarketKey key in _spotKeys)
        {
            SpotState s = _spots[key];
            if (s.Instrument is null || s.LastClose <= 0m)
            {
                continue;
            }

            decimal curQty = Math.Max(0m, Portfolio.NetPosition(key));
            if (curQty <= 0m)
            {
                continue;
            }

            decimal curW = currentWeights[key];
            decimal tgtW = targetWeights[key];
            if (!CrisisHedgeMath.ShouldRebalanceWeight(curW, tgtW, Config.SpotDeadband) || tgtW >= curW)
            {
                continue;
            }

            decimal rawSellQty = tgtW == 0m
                ? curQty
                : curQty - ((tgtW * totalEquity) / s.LastClose);

            if (spotAccount.Type == AccountType.Cash && s.Instrument.BaseCurrency is { } baseCcy)
            {
                decimal freeBase = spotAccount.BalanceFree(baseCcy)?.Amount ?? rawSellQty;
                rawSellQty = Math.Min(rawSellQty, freeBase);
            }

            Quantity sellQty = s.Instrument.MakeQuantity(Math.Max(0m, rawSellQty), roundDown: true);
            if (!IsValidOrderSize(s.Instrument, sellQty, s.LastClose))
            {
                continue;
            }

            LimitOrder sellOrder = OrderFactory.Limit(
                key,
                OrderSide.Sell,
                sellQty,
                s.Instrument.MakePrice(s.LastClose),
                TimeInForce.Gtc,
                reduceOnly: true,
                tags: [tgtW == 0m ? "SPOT_EXIT" : "SPOT_TRIM"]);
            s.ActiveOrderId = sellOrder.ClientOrderId;
            SubmitOrder(sellOrder);
        }

        // Pass 2: Spot buys and additions bounded strictly by available Spot cash / margin.
        decimal freeSpotQuote = spotAccount.BalanceFree(_settlementCurrency)?.Amount ?? 0m;
        decimal maxBuyNotional = spotAccount.Type == AccountType.Cash
            ? Math.Max(0m, freeSpotQuote / (1m + Config.SpotFeeReserveRatio))
            : Math.Max(0m, (freeSpotQuote * Config.MaxMarginUtilization * Config.Leverage) / (1m + Config.SpotFeeReserveRatio));

        foreach (MarketKey key in _spotKeys)
        {
            SpotState s = _spots[key];
            if (s.Instrument is null || s.LastClose <= 0m || s.ActiveOrderId is not null)
            {
                continue;
            }

            decimal curW = currentWeights[key];
            decimal tgtW = targetWeights[key];
            if (tgtW <= curW || !CrisisHedgeMath.ShouldRebalanceWeight(curW, tgtW, Config.SpotDeadband))
            {
                continue;
            }

            decimal desiredDeltaNotional = (tgtW - curW) * totalEquity;
            decimal buyNotional = Math.Min(desiredDeltaNotional, maxBuyNotional);
            if (buyNotional < Config.MinOrderNotionalQuote)
            {
                continue;
            }

            Quantity buyQty = s.Instrument.MakeQuantity(buyNotional / s.LastClose, roundDown: true);
            if (!IsValidOrderSize(s.Instrument, buyQty, s.LastClose))
            {
                continue;
            }

            LimitOrder buyOrder = OrderFactory.Limit(
                key,
                OrderSide.Buy,
                buyQty,
                s.Instrument.MakePrice(s.LastClose),
                TimeInForce.Gtc,
                tags: [curW == 0m ? "SPOT_ENTRY" : "SPOT_ADD"]);
            s.ActiveOrderId = buyOrder.ClientOrderId;
            SubmitOrder(buyOrder);

            decimal usedNotional = buyQty.Value * s.LastClose * (1m + Config.SpotFeeReserveRatio);
            maxBuyNotional = Math.Max(0m, maxBuyNotional - usedNotional);
        }
    }

    private void ExecutePerpOverlay(
        Account perpAccount,
        decimal perpEquity,
        decimal totalEquity,
        decimal currentOpenPerpNotional,
        PerpOverlayResult overlay,
        bool useEmergencyCollar)
    {
        decimal desiredBtcNotional = overlay.TargetBtcShortWeight * totalEquity;
        decimal desiredEthNotional = overlay.TargetEthShortWeight * totalEquity;

        // Enforce isolated perp wallet liquidation shield when Spot & Perp run on separated wallets.
        bool marginTrim = false;
        if (!_isUnifiedVenue)
        {
            (desiredBtcNotional, desiredEthNotional, marginTrim) = CrisisHedgeMath.ApplyIsolatedPerpWalletShield(
                desiredBtcNotional,
                desiredEthNotional,
                currentOpenPerpNotional,
                perpEquity,
                Config.MaxPerpNotionalToWalletRatio,
                Config.MinPerpEquityBuffer);
        }

        Dictionary<MarketKey, decimal> targetShortNotionals = new()
        {
            [Config.BtcPerpMarketKey] = desiredBtcNotional,
            [Config.EthPerpMarketKey] = desiredEthNotional,
        };

        // Pass 1: Cover / reduce short perpetuals first to release margin synchronously.
        foreach (MarketKey key in _perpKeys)
        {
            PerpState p = _perps[key];
            if (p.Instrument is null || p.LastClose <= 0m)
            {
                continue;
            }

            CancelPerpOrder(p);
            decimal signedQty = Portfolio.NetPosition(key);
            decimal curShortQty = signedQty < 0m ? -signedQty : 0m;
            decimal curShortW = (curShortQty * p.LastClose) / totalEquity;
            decimal tgtShortNotional = targetShortNotionals[key];
            decimal tgtShortW = tgtShortNotional / totalEquity;

            if (curShortQty <= 0m)
            {
                continue;
            }

            bool forceReduce = marginTrim || overlay.EmergencyShortFunding;
            if (!forceReduce && (!CrisisHedgeMath.ShouldRebalanceWeight(curShortW, tgtShortW, Config.PerpDeadband) || tgtShortW >= curShortW))
            {
                continue;
            }

            if (tgtShortW >= curShortW)
            {
                continue;
            }

            decimal rawCoverQty = tgtShortNotional <= 0m
                ? curShortQty
                : curShortQty - (tgtShortNotional / p.LastClose);

            Quantity coverQty = p.Instrument.MakeQuantity(Math.Max(0m, rawCoverQty), roundDown: true);
            if (!IsValidOrderSize(p.Instrument, coverQty, p.LastClose))
            {
                continue;
            }

            decimal limitPx = (useEmergencyCollar || forceReduce)
                ? p.LastClose * (1m + Config.EmergencyCollarPct)
                : p.LastClose;

            LimitOrder coverOrder = OrderFactory.Limit(
                key,
                OrderSide.Buy,
                coverQty,
                p.Instrument.MakePrice(limitPx),
                TimeInForce.Gtc,
                reduceOnly: true,
                tags: [marginTrim ? "PERP_MARGIN_TRIM" : (tgtShortNotional <= 0m ? "PERP_COVER_EXIT" : "PERP_COVER_TRIM")]);
            p.ActiveOrderId = coverOrder.ClientOrderId;
            SubmitOrder(coverOrder);
        }

        if (marginTrim)
        {
            return;
        }

        // Pass 2: Open / expand short perpetual hedges respecting isolated free margin.
        decimal freePerpQuote = perpAccount.BalanceFree(_settlementCurrency)?.Amount ?? 0m;
        decimal maxAddPerpNotional = Math.Max(0m, (freePerpQuote * Config.MaxMarginUtilization * Config.Leverage) / (1m + Config.PerpFeeReserveRatio));

        foreach (MarketKey key in _perpKeys)
        {
            PerpState p = _perps[key];
            if (p.Instrument is null || p.LastClose <= 0m || p.ActiveOrderId is not null)
            {
                continue;
            }

            decimal signedQty = Portfolio.NetPosition(key);
            decimal curShortQty = signedQty < 0m ? -signedQty : 0m;
            decimal curShortW = (curShortQty * p.LastClose) / totalEquity;
            decimal tgtShortNotional = targetShortNotionals[key];
            decimal tgtShortW = tgtShortNotional / totalEquity;

            if (tgtShortW <= curShortW || !CrisisHedgeMath.ShouldRebalanceWeight(curShortW, tgtShortW, Config.PerpDeadband))
            {
                continue;
            }

            decimal desiredDelta = tgtShortNotional - (curShortQty * p.LastClose);
            decimal addNotional = Math.Min(desiredDelta, maxAddPerpNotional);
            if (addNotional < Config.MinOrderNotionalQuote)
            {
                continue;
            }

            Quantity shortQty = p.Instrument.MakeQuantity(addNotional / p.LastClose, roundDown: true);
            if (!IsValidOrderSize(p.Instrument, shortQty, p.LastClose))
            {
                continue;
            }

            string tag = overlay.Regime switch
            {
                HedgeRegime.BullCarryOverlay => "PERP_CARRY_HEDGE",
                HedgeRegime.SystemicStressShield => "PERP_STRESS_SHIELD",
                HedgeRegime.BearCrisisAlpha => "PERP_CRISIS_ALPHA",
                _ => "PERP_HEDGE_ADD",
            };

            LimitOrder shortOrder = OrderFactory.Limit(
                key,
                OrderSide.Sell,
                shortQty,
                p.Instrument.MakePrice(p.LastClose),
                TimeInForce.Gtc,
                tags: [tag]);
            p.ActiveOrderId = shortOrder.ClientOrderId;
            SubmitOrder(shortOrder);

            decimal usedNotional = shortQty.Value * p.LastClose * (1m + Config.PerpFeeReserveRatio);
            maxAddPerpNotional = Math.Max(0m, maxAddPerpNotional - usedNotional);
        }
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
        if (_spots.TryGetValue(e.MarketKey, out SpotState? s) && s.ActiveOrderId == e.ClientOrderId)
        {
            Order? ord = Cache.Order(e.ClientOrderId);
            if (ord is null || ord.IsClosed) { s.ActiveOrderId = null; }
        }
        else if (_perps.TryGetValue(e.MarketKey, out PerpState? p) && p.ActiveOrderId == e.ClientOrderId)
        {
            Order? ord = Cache.Order(e.ClientOrderId);
            if (ord is null || ord.IsClosed) { p.ActiveOrderId = null; }
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (_spots.TryGetValue(e.MarketKey, out SpotState? s) && s.ActiveOrderId == e.ClientOrderId)
        {
            s.ActiveOrderId = null;
        }
        else if (_perps.TryGetValue(e.MarketKey, out PerpState? p) && p.ActiveOrderId == e.ClientOrderId)
        {
            p.ActiveOrderId = null;
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        if (_spots.TryGetValue(e.MarketKey, out SpotState? s) && s.ActiveOrderId == e.ClientOrderId)
        {
            s.ActiveOrderId = null;
        }
        else if (_perps.TryGetValue(e.MarketKey, out PerpState? p) && p.ActiveOrderId == e.ClientOrderId)
        {
            p.ActiveOrderId = null;
        }
    }

    protected override void OnStop()
    {
        CancelAllOrdersAllInstruments();
        foreach (SpotState s in _spots.Values) { s.ActiveOrderId = null; }
        foreach (PerpState p in _perps.Values) { p.ActiveOrderId = null; }
    }
}

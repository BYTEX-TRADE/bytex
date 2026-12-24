using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Examples.Oracle;

namespace Bytex.Backtest.Tests;

public sealed class OracleStrategyTests
{
    private static readonly OracleRegimeThresholds Thresholds = new();

    [Fact]
    public void ClassifierIdentifiesTrendRangeAndVolatilityExtremes()
    {
        Assert.Equal(OracleRegime.StrongUptrend, OracleRegimeDetector.Classify(Features(), Thresholds).Regime);
        Assert.Equal(OracleRegime.StrongDowntrend, OracleRegimeDetector.Classify(
            Features(emaFast: 99m, emaSlow: 100m), Thresholds).Regime);
        Assert.Equal(OracleRegime.Ranging, OracleRegimeDetector.Classify(
            Features(adx: 15m, emaFast: 100.01m, emaSlow: 100m, rsi: 50m, upper: 101m, lower: 99m), Thresholds).Regime);
        Assert.Equal(OracleRegime.HighVolatility, OracleRegimeDetector.Classify(Features(atr: 3m), Thresholds).Regime);
        Assert.Equal(OracleRegime.LowVolatility, OracleRegimeDetector.Classify(
            Features(emaFast: 100.01m, adx: 10m, atr: 0.1m), Thresholds).Regime);
        Assert.Equal(OracleRegime.Uncertain, OracleRegimeDetector.Classify(Features(sufficient: false), Thresholds).Regime);
        Assert.Equal(OracleRegime.Uncertain, OracleRegimeDetector.Classify(Features(stale: true), Thresholds).Regime);
    }

    [Fact]
    public void RegimeThresholdsIncludeTheirDocumentedBoundaryValues()
    {
        Assert.Equal(OracleRegime.StrongUptrend, OracleRegimeDetector.Classify(
            Features(emaFast: 100.05m, adx: 25m), Thresholds).Regime);
        Assert.Equal(OracleRegime.HighVolatility, OracleRegimeDetector.Classify(
            Features(atr: 2m), Thresholds).Regime);
        Assert.Equal(OracleRegime.LowVolatility, OracleRegimeDetector.Classify(
            Features(emaFast: 100.01m, adx: 10m, atr: 0.2m), Thresholds).Regime);
    }

    [Fact]
    public void RegimeChangeRequiresConfiguredConfirmationBars()
    {
        OracleRegimeDetector detector = new(Thresholds);
        Assert.Equal(OracleRegime.StrongUptrend, detector.Update(Features()).Regime);

        OracleRegimeAnalysis pending = detector.Update(Features(emaFast: 100.01m, adx: 10m, atr: 0.1m));
        Assert.Equal(OracleRegime.StrongUptrend, pending.Regime);
        Assert.Equal(OracleRegime.LowVolatility, pending.CandidateRegime);

        OracleRegimeAnalysis confirmed = detector.Update(Features(emaFast: 100.01m, adx: 10m, atr: 0.1m));
        Assert.Equal(OracleRegime.LowVolatility, confirmed.Regime);
        Assert.Null(confirmed.CandidateRegime);
    }

    [Fact]
    public void SignalAndOpportunityRejectConflictingOrStaleEvidence()
    {
        OracleMarketFeatures conflicting = Features(rsi: 40m);
        OracleRegimeAnalysis trend = OracleRegimeDetector.Classify(conflicting, Thresholds);
        OracleSignalAnalysis signals = OracleSignalAnalyzer.Evaluate(conflicting, trend, new OracleSignalWeights());
        Assert.True(signals.IsConflicting);

        IReadOnlyList<OracleRejectionReason> reasons = OracleOpportunityEvaluator.Evaluate(
            conflicting with { IsStale = true }, trend, signals, new OracleOpportunityPolicy(),
            2m, 1.5m, accountAvailable: true, cooldownActive: false,
            exposureAvailable: true, positionCapacityAvailable: true, orderCapacityAvailable: true);

        Assert.Contains(OracleRejectionReason.StaleMarketData, reasons);
        Assert.Contains(OracleRejectionReason.ConflictingSignals, reasons);

        IReadOnlyList<OracleRejectionReason> unassessedRiskReward = OracleOpportunityEvaluator.Evaluate(
            conflicting, trend, signals, new OracleOpportunityPolicy(),
            null, 1.5m, accountAvailable: true, cooldownActive: false,
            exposureAvailable: true, positionCapacityAvailable: true, orderCapacityAvailable: true);
        Assert.DoesNotContain(OracleRejectionReason.PoorRiskReward, unassessedRiskReward);
    }

    [Fact]
    public void RiskSizingRespectsExposureAndPositionCapsAndRejectsMissingFunds()
    {
        CurrencyPair instrument = TestInstruments.Spot();
        Account account = CreateAccount(10_000m);
        OracleMarketFeatures features = Features();
        OracleRiskParameters parameters = new()
        {
            MaximumPositionSize = 10m,
            MaximumExposure = 500m,
        };

        OracleRiskAssessment allowed = OracleRiskManager.Assess(
            instrument, account, features, 101.5m, 0m, 0m, parameters);
        Assert.True(allowed.IsAllowed);
        Assert.Equal(5m, allowed.Quantity.Value);
        Assert.Equal(1.5m, allowed.RiskReward);
        Assert.Equal(5m, allowed.EstimatedRisk);
        Assert.Equal(50m, allowed.RiskBudget);

        OracleRiskAssessment noFunds = OracleRiskManager.Assess(
            instrument, null, features, 101.5m, 0m, 0m, parameters);
        Assert.False(noFunds.IsAllowed);
        Assert.Contains(OracleRejectionReason.AccountUnavailable, noFunds.RejectionReasons);

        OracleRiskAssessment stale = OracleRiskManager.Assess(
            instrument, account, Features(stale: true), 101.5m, 0m, 0m, parameters);
        Assert.False(stale.IsAllowed);
        Assert.Contains(OracleRejectionReason.StaleMarketData, stale.RejectionReasons);

        OracleRiskAssessment insufficient = OracleRiskManager.Assess(
            instrument, account, Features(sufficient: false), 101.5m, 0m, 0m, parameters);
        Assert.False(insufficient.IsAllowed);
        Assert.Contains(OracleRejectionReason.InsufficientData, insufficient.RejectionReasons);

        OracleRiskAssessment belowMinimum = OracleRiskManager.Assess(
            instrument, CreateAccount(0.0001m), features, 101.5m, 0m, 0m,
            parameters with { MaximumExposure = 10_000m, MaximumPositionSize = 10m });
        Assert.False(belowMinimum.IsAllowed);
        Assert.Contains(OracleRejectionReason.QuantityBelowMinimum, belowMinimum.RejectionReasons);
    }

    [Fact]
    public void RiskSizingAllowsQuoteSettledSpotAndRejectsMismatchedSettlementCurrency()
    {
        OracleMarketFeatures features = Features();
        Account account = CreateAccount(10_000m);
        OracleRiskParameters parameters = new()
        {
            MaximumPositionSize = 10m,
            MaximumExposure = 500m,
        };

        OracleRiskAssessment quoteSettled = OracleRiskManager.Assess(
            TestInstruments.Spot(), account, features, 101.5m, 0m, 0m, parameters);
        Assert.True(quoteSettled.IsAllowed);
        Assert.Equal(50m, quoteSettled.RiskBudget);

        OracleRiskAssessment mismatchedSettlement = OracleRiskManager.Assess(
            PerpetualWithSettlement(Currencies.BTC), account, features, 101.5m, 0m, 0m, parameters);
        Assert.False(mismatchedSettlement.IsAllowed);
        Assert.Contains(OracleRejectionReason.UnsupportedSettlementCurrency, mismatchedSettlement.RejectionReasons);
        Assert.Null(mismatchedSettlement.RiskBudget);
        Assert.Null(mismatchedSettlement.EstimatedRisk);
    }

    [Fact]
    public void RiskSizingRejectsInverseAndInvalidCurrencyConfigurations()
    {
        OracleMarketFeatures features = Features();
        Account account = CreateAccount(10_000m);
        OracleRiskParameters parameters = new();

        OracleRiskAssessment inverse = OracleRiskManager.Assess(
            TestInstruments.InversePerp(), account, features, 101.5m, 0m, 0m, parameters);
        Assert.False(inverse.IsAllowed);
        Assert.Contains(OracleRejectionReason.UnsupportedInstrument, inverse.RejectionReasons);
        Assert.Null(inverse.RiskBudget);

        OracleRiskAssessment missingBase = OracleRiskManager.Assess(
            new BareInstrument(new InstrumentSpec
            {
                Id = new MarketKey(new Symbol("NO-BASE"), TestInstruments.Sim),
                AssetClass = AssetClass.Crypto,
                InstrumentClass = InstrumentClass.Spot,
                QuoteCurrency = Currencies.USDT,
                PricePrecision = 2,
                SizePrecision = 3,
                PriceIncrement = new Price(0.01m, 2),
                SizeIncrement = new Quantity(0.001m, 3),
            }),
            account, features, 101.5m, 0m, 0m, parameters);
        Assert.False(missingBase.IsAllowed);
        Assert.Contains(OracleRejectionReason.InvalidCurrencyConfiguration, missingBase.RejectionReasons);
        Assert.Null(missingBase.RiskBudget);

        Assert.Throws<ArgumentException>(() => new CryptoPerpetual(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("BTCUSDT-MISSING-BASE"), TestInstruments.Sim),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USDT,
            PricePrecision = 2,
            SizePrecision = 3,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.001m, 3),
        }));
        Assert.Throws<ArgumentException>(() => new Currency(string.Empty, 8, 0, "Invalid", CurrencyType.Crypto));
    }

    [Fact]
    public void RiskSizingRejectsUnsupportedSettlementBeforeCalculatingRiskBudget()
    {
        Account account = CreateAccount(10_000m);
        OracleRiskAssessment assessment = OracleRiskManager.Assess(
            PerpetualWithSettlement(new Currency("ALT", 8, 0, "Alternate settlement", CurrencyType.Crypto)),
            account, Features(), 101.5m, 0m, 0m, new OracleRiskParameters());

        Assert.False(assessment.IsAllowed);
        Assert.Contains(OracleRejectionReason.UnsupportedSettlementCurrency, assessment.RejectionReasons);
        Assert.Null(assessment.RiskBudget);
    }

    [Fact]
    public void AnalyticsSummarizeNetResultsAndDurations()
    {
        OracleClosedTrade[] trades =
        [
            new(default, OracleRegime.StrongUptrend, 20m, TimeSpan.FromMinutes(10)),
            new(default, OracleRegime.Ranging, -10m, TimeSpan.FromMinutes(20)),
            new(default, OracleRegime.Ranging, 0m, null),
        ];

        OraclePerformanceSummary summary = OracleAnalytics.Summarize(trades);
        Assert.Equal(3, summary.Trades);
        Assert.Equal(1, summary.Winners);
        Assert.Equal(1, summary.Losers);
        Assert.Equal(10m, summary.RealizedPnl);
        Assert.Equal(2m, summary.ProfitFactor);
        Assert.Equal(TimeSpan.FromMinutes(15), summary.AverageHoldingPeriod);
        Assert.Equal(2, OracleAnalytics.ByRegime(trades)[OracleRegime.Ranging].Trades);
    }

    [Fact]
    public void StrategySubmitsLongEntryOnlyAfterIndicatorsWarmUpAndFillsOnLaterBar()
    {
        using SimHarness harness = SimHarness.Spot();
        CandleSeries series = new(harness.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        OracleStrategy strategy = new(new OracleConfig
        {
            StrategyId = new StrategyId("Oracle-Integration-Test"),
            MarketKey = harness.Id,
            CandleSeries = series,
        });
        harness.Engine.AddStrategy(strategy);

        decimal price = 10_000m;
        for (int i = 1; i <= 100; i++)
        {
            decimal close = price + 20m;
            harness.Bar(i * 60_000L, price, close + 15m, price - 15m, close);
            price = close;
        }

        harness.Run();

        Assert.Contains(strategy.Decisions, d => d.Action == OracleAction.EnterLong);
        UnixNanos entryTime = strategy.Decisions.First(d => d.Action == OracleAction.EnterLong).Timestamp;
        Assert.Contains(harness.Events.OfType<OrderFilled>(), fill => fill.EventTime > entryTime);
        Assert.NotEmpty(strategy.ClosedTrades);
        Assert.DoesNotContain(strategy.Decisions, d =>
            d.Action == OracleAction.NoTrade &&
            d.Regime == OracleRegime.StrongDowntrend &&
            d.RejectionReasons.Contains(OracleRejectionReason.PoorRiskReward));
    }

    [Fact]
    public void StrategyBoundsDecisionAndClosedTradeHistory()
    {
        using SimHarness harness = SimHarness.Spot();
        CandleSeries series = new(harness.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        OracleStrategy strategy = new(new OracleConfig
        {
            StrategyId = new StrategyId("Oracle-Bounded-History-Test"),
            MarketKey = harness.Id,
            CandleSeries = series,
            MaximumDecisionHistory = 5,
            MaximumClosedTradeHistory = 1,
        });
        harness.Engine.AddStrategy(strategy);

        decimal price = 10_000m;
        for (int i = 1; i <= 100; i++)
        {
            decimal close = price + 20m;
            harness.Bar(i * 60_000L, price, close + 15m, price - 15m, close);
            price = close;
        }

        harness.Run();

        Assert.Equal(5, strategy.Decisions.Count);
        Assert.NotEmpty(strategy.ClosedTrades);
        Assert.InRange(strategy.ClosedTrades.Count, 1, 1);
    }

    [Fact]
    public void StrategyDoesNotManageAnotherStrategiesLongPosition()
    {
        using SimHarness harness = SimHarness.Spot();
        OracleStrategy oracle = CreateOracle(harness, "Oracle-Foreign-Position-Test");
        harness.Engine.AddStrategy(oracle);
        bool submitted = false;
        harness.Strategy.BarHandler = (script, _) =>
        {
            if (!submitted)
            {
                submitted = true;
                script.Submit(script.Orders.Market(harness.Id, OrderSide.Buy, harness.Qty(1m)));
            }
        };

        for (int i = 1; i <= 8; i++)
        {
            harness.Bar(i * 60_000L, 10_000m, 10_020m, 9_980m, 10_000m);
        }

        harness.Run();

        Assert.Single(harness.Engine.Cache.PositionsOpen(strategyId: harness.Strategy.StrategyId));
        Assert.DoesNotContain(oracle.Decisions, decision =>
            decision.Action is OracleAction.Hold or OracleAction.ExitLong);
    }

    [Fact]
    public void OracleClosesOnlyItsOwnLongWhenAnotherStrategyAlsoHoldsTheMarket()
    {
        using SimHarness harness = SimHarness.Spot();
        OracleStrategy oracle = CreateOracle(
            harness,
            "Oracle-Shared-Market-Test",
            new OracleRiskParameters
            {
                StopLossAtrMultiple = 150m,
                TakeProfitAtrMultiple = 300m,
            });
        harness.Engine.AddStrategy(oracle);

        bool externalOrderSubmitted = false;
        harness.Strategy.BarHandler = (script, _) =>
        {
            if (!externalOrderSubmitted &&
                script.Store.PositionsOpen(marketKey: harness.Id, strategyId: oracle.StrategyId).Count > 0)
            {
                externalOrderSubmitted = true;
                script.Submit(script.Orders.Market(harness.Id, OrderSide.Buy, harness.Qty(1m)));
            }
        };

        decimal price = 10_000m;
        for (int i = 1; i <= 60; i++)
        {
            decimal close = price + 20m;
            harness.Bar(i * 60_000L, price, close + 15m, price - 15m, close);
            price = close;
        }

        harness.Engine.Run(streaming: true);

        Position oraclePosition = Assert.Single(
            harness.Engine.Cache.PositionsOpen(marketKey: harness.Id, strategyId: oracle.StrategyId));
        Assert.True(externalOrderSubmitted);

        for (int i = 61; i <= 130; i++)
        {
            decimal close = price - 50m;
            harness.Bar(i * 60_000L, price, price + 10m, close - 10m, close);
            price = close;
        }

        harness.Engine.Run(streaming: true);

        Assert.Empty(harness.Engine.Cache.PositionsOpen(marketKey: harness.Id, strategyId: oracle.StrategyId));
        Assert.NotEmpty(harness.Engine.Cache.PositionsOpen(marketKey: harness.Id, strategyId: harness.Strategy.StrategyId));
        Assert.Contains(oracle.Decisions, decision => decision.Action == OracleAction.ExitLong);
        Assert.DoesNotContain(harness.Engine.Cache.Positions(), position =>
            position.StrategyId == oracle.StrategyId && position.Id == oraclePosition.Id && position.IsOpen);
    }

    private static OracleMarketFeatures Features(
        decimal close = 100m,
        decimal emaFast = 101m,
        decimal emaSlow = 100m,
        decimal adx = 35m,
        decimal atr = 0.5m,
        decimal rsi = 60m,
        decimal upper = 102m,
        decimal middle = 100m,
        decimal lower = 98m,
        bool sufficient = true,
        bool stale = false) =>
        new(close, emaFast, emaSlow, adx, atr, rsi, upper, middle, lower, sufficient, stale);

    private static Account CreateAccount(decimal free)
    {
        AccountId id = new("oracle-test-account");
        AccountState state = new(
            id, AccountType.Cash, null, true,
            [AccountBalance.Unlocked(new Money(free, Currencies.USDT))],
            [], new Dictionary<string, string>(), Guid.NewGuid(), new UnixNanos(0), new UnixNanos(0));
        return new CashAccount(state);
    }

    private static OracleStrategy CreateOracle(
        SimHarness harness,
        string strategyId,
        OracleRiskParameters? risk = null) =>
        new(new OracleConfig
        {
            StrategyId = new StrategyId(strategyId),
            MarketKey = harness.Id,
            CandleSeries = new CandleSeries(
                harness.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last)),
            Risk = risk ?? new OracleRiskParameters(),
        });

    private static CryptoPerpetual PerpetualWithSettlement(Currency settlement) =>
        new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("BTCUSDT-ALT-SETTLEMENT"), TestInstruments.Sim),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            SettlementCurrency = settlement,
            PricePrecision = 2,
            SizePrecision = 3,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.001m, 3),
        });

    private sealed class BareInstrument(InstrumentSpec spec) : Instrument(spec);
}

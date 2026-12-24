# ORACLE Phase 2 — Engineering Review

**Review date:** 2026-12-23  
**Scope:** Read-only engineering review of the ten ORACLE-related files in the worktree, the tagged benchmark project, relevant BYTEX strategy/backtest/account code, the original ORACLE implementation brief, and the reproducible 5,000-bar CLI run.  
**Disposition:** Review complete. No implementation fixes or Phase 3 work were performed. The only file created for this review is this report.

## Executive assessment

Phase 2 delivers a buildable, deterministic educational strategy example with six regime labels, heuristic weighted signals, structured per-bar decisions, capped long-only position sizing, bracket orders, simple trade analytics, and an in-memory synthetic comparison to an EMA baseline. It is a useful BYTEX integration prototype.

It does **not** yet deliver the original brief's “complete, competition-ready trading intelligence system.” Important differentiators are only partially implemented: high/low volatility are rejected rather than handled adaptively; no-trade counts are not reported by reason; risk and execution outcomes are not sufficiently tracked; the demonstration omits the promised per-decision explanation; and performance reporting is incomplete and mislabeled about fees. Several requested lifecycle and risk behaviors are untested. The one short synthetic run is not evidence of general strategy performance.

The reported `-82.19894366 USDT` is the net result **after** the `124.00388647 USDT` of commissions for this USDT-settled spot instrument. It is not ex-fees. Adding those commissions back gives an aggregate pre-fee result of `+41.80494281 USDT`. The available output does not provide the separate sums of winning and losing trade P&L, nor average winning/losing trades. Those must not be inferred from the rounded profit factor.

## 1. Files reviewed

The ten changed ORACLE-related files are:

| File | Responsibility |
|---|---|
| `docs/ORACLE_PHASE_1_AUDIT.md` | Original Phase 1 audit; its status and post-audit authorization note were updated, and the implementation files were listed. It remains a historical audit, not a Phase 2 requirements or security sign-off. |
| `docs/concepts/README.md` | Adds the ORACLE concepts-page index entry. |
| `docs/concepts/oracle.md` | Describes the example, command, decision flow, risk and limitations. Its statement that `PositionClosed.RealizedPnl` excludes commission is incorrect for the reviewed instrument/run (see §9). |
| `examples/Bytex.Examples/Oracle/OracleModels.cs` | Regime/direction/action/rejection enums, configuration and analysis records, decision/trade records, and `OracleAnalytics`. |
| `examples/Bytex.Examples/Oracle/OracleIntelligence.cs` | Deterministic regime classifier and hysteresis, weighted signal analysis, and opportunity/rejection evaluation. |
| `examples/Bytex.Examples/Oracle/OracleRiskManager.cs` | ATR-stop-based quantity sizing, price rounding, account-balance check, and position/exposure/cash caps. |
| `examples/Bytex.Examples/Oracle/OracleStrategy.cs` | Typed Strategy SDK integration: indicators, entries, exits, cooldown, decision history, bracket submission, and position/order callbacks. |
| `examples/Bytex.Examples/Program.cs` | Adds `backtest-oracle`, creates shared synthetic bars, runs ORACLE and an EMA-cross baseline in separate engines, and prints summaries. |
| `tests/Bytex.Backtest.Tests/Bytex.Backtest.Tests.csproj` | Adds a project reference from the backtest tests to the examples executable project so its strategy can be exercised. |
| `tests/Bytex.Backtest.Tests/OracleStrategyTests.cs` | Six ORACLE-specific unit/integration tests. |

The tagged `bench/Bytex.Benchmarks/Bytex.Benchmarks.csproj` was inspected and is **not** one of the ten changed files. It remains an executable, non-packable BenchmarkDotNet project with analyzers disabled and references to Core, Data, Indicators, and Backtest; it has no ORACLE-specific reference or change.

## 2. Actual architecture and responsibilities

The implementation is a single `Bytex.Examples` assembly, not a set of separate projects. Its logical separation is modest and appropriate for an example:

1. `OracleModels.cs` defines data contracts and aggregation types.
2. `OracleRegimeDetector` classifies the feature snapshot and maintains transition state.
3. `OracleSignalAnalyzer` converts features and regime into bullish/bearish evidence, agreement, strength, and heuristic confidence.
4. `OracleOpportunityEvaluator` applies signal, regime, account/capacity, cooldown, and reward/risk gates, returning reason codes.
5. `OracleRiskManager` sizes a candidate long using account free quote balance and hard caps.
6. `OracleStrategy : Strategy<OracleConfig>` wires EMA, ADX, ATR, RSI, and Bollinger Bands to `OnBar`, records decisions, submits/monitors orders, and aggregates position-close events.
7. `Program.BacktestOracle` runs the example in-memory against a simple EMA-cross strategy.

The strategy has one configured `MarketKey` and `CandleSeries`; this is not a multi-instrument portfolio allocator. The execution layer uses BYTEX's existing `OrderFactory.BracketOrder`, `SubmitOrderList`, `CancelAllOrders`, and `CloseAllPositions`. It does not modify Core, adapters, or the matching engine.

The responsibility boundaries are not fully expressed in the decision record. For example, `OracleDecisionRecord` includes signal evidence and reason codes but not a structured risk assessment, explicit expected risk amount, risk/reward field, active configuration snapshot, or distinct `SignalStrength`/`RegimeCandidate` fields. “Explainable” currently means evidence strings and a rationale, not a complete audit trace from input snapshot through order outcome.

## 3. Regime classification and hysteresis

`OracleRegimeDetector.Classify` first rejects insufficient/invalid features and stale data as `Uncertain`. For valid data it applies the following ordered rules:

1. **High volatility:** `ATR / Close * 100 >= HighVolatilityAtrPercent` (default 2%).
2. **Trend:** `ADX >= TrendAdx` (25) and absolute EMA separation as a percentage of close `>= MinimumTrendSeparationPercent` (0.05%). Fast EMA above slow means `StrongUptrend`; otherwise `StrongDowntrend`.
3. **Low volatility:** ATR percentage `<= LowVolatilityAtrPercent` (0.2%).
4. **Range:** `ADX <= RangeAdx` (20) and Bollinger width percentage `<= MaximumRangeBollingerWidthPercent` (4%).
5. Otherwise `Uncertain`.

The order matters: a sufficiently strong EMA/ADX trend is classified before the low-volatility rule; high volatility takes precedence over trend. ADX in the gap between the range and trend cutoffs can fall through to `Uncertain`.

Regime confidence is a deterministic hand-built score, clamped to 0–100:

- Trend: `60 + 1.5 * (ADX - TrendAdx) + 10 * (EMASeparationPercent - MinimumTrendSeparationPercent)`.
- High volatility: `65 + 5 * (ATRPercent - HighVolatilityAtrPercent)`.
- Low volatility: `65 + 20 * (LowVolatilityAtrPercent - ATRPercent)`.
- Range: `60 + (RangeAdx - ADX) + 2 * (MaximumRangeBollingerWidthPercent - BollingerWidthPercent)`.
- Uncertain fallback: 25; invalid/insufficient/stale data: 0.

These are heuristic scores with no calibration or empirical reliability study. They are not probabilities.

The detector immediately adopts its first non-uncertain classification. A subsequent different non-uncertain classification must occur for `RegimeConfirmationBars` consecutive calls (default 2) before replacing the confirmed regime. While pending, the output retains the old confirmed regime, reports the candidate, caps confidence at 49, and adds transition evidence. An uncertain reading clears the candidate count and returns `Uncertain` immediately; it does not hold the old regime. Consequently an open position can be exited on one uncertain bar despite the regime hysteresis.

The detector validates basic threshold ordering but does not constrain ADX cutoffs to the indicator's conventional 0–100 range. Tests cover an uptrend, a range, volatility extremes, insufficient/stale data, and one two-bar transition. They do not test strong downtrend, ADX/ATR/EMA threshold boundaries, transition interruption, or a full stream-level reproducibility case.

## 4. Signal scoring and opportunity evaluation

`OracleSignalAnalyzer` adds weighted evidence (defaults: trend 45, momentum 30, range position 25):

- In a trend regime, fast EMA above/below slow EMA contributes bullish/bearish trend weight. RSI above/below 50 contributes bullish/bearish momentum weight. RSI exactly 50 contributes neither momentum evidence nor active momentum weight.
- In a range, RSI `<=35` contributes bullish momentum and RSI `>=65` bearish momentum. A close at/below the lower Bollinger band contributes bullish range-position weight; a close at/above the upper band contributes bearish weight. The range-position weight is included in active weight even when price is inside the bands.
- Other regimes do not produce directional rules.

Let `B` and `S` be bullish and bearish evidence sums, `W` the active weight, and `E=B+S`:

- Strength = `abs(B-S)/W * 100` (or 0 when `W=0`).
- Agreement = `max(B,S)/E * 100` (or 0 when `E=0`).
- Direction is the larger of `B` or `S`, otherwise neutral.
- Conflict is true whenever both `B>0` and `S>0`.
- Confidence = clamp(`0.6 * Strength + 0.4 * RegimeConfidence`, 0, 100).

The score is deterministic, configurable by weights, and explicitly not calibrated. Signal strength, agreement, and regime confidence are calculated separately internally, but the decision record omits the strength and conflict fields, reducing downstream interpretability.

The evaluator's default gates are minimum confidence 55, minimum agreement 60, and minimum risk/reward 1.5. It returns structured reasons for insufficient/invalid data, stale data, uncertain/high-/low-volatility regimes, conflict/low agreement, neutral direction, low confidence, poor risk/reward, unavailable account, cooldown, exposure/position/order caps, and an existing position/order conflict. High-/low-volatility rejection switches are configurable in `OracleOpportunityPolicy`.

An integration defect makes these reason codes noisy: `OracleStrategy.TryEnter` constructs an empty risk assessment with `RiskReward=0` whenever a bullish entry candidate is not formed (including ordinary neutral/downtrend/no-signal bars), but still calls the evaluator with that zero and the 1.5 minimum. `PoorRiskReward` is therefore attached even though no risk/reward was assessed. The routine also supplies account/capacity checks for non-candidates. The decision action can be a reasonable `NoTrade`, but its reason list is not reliably a list of causes for rejecting a real opportunity.

## 5. No-trade behavior and reasons

The strategy defines an entry candidate only for bullish signals in `StrongUptrend` or `Ranging`. Other regimes/directions cannot enter. If the candidate passes all gates and sizing, it records `EnterLong`; otherwise it records `NoTrade`. If already net long, it records `Hold` unless a strong downtrend, high volatility, uncertainty, or sufficiently confident/agreed bearish signal triggers `ExitLong`.

Notable limitations:

- `RejectHighVolatility=false` or `RejectLowVolatility=false` does not enable trading those regimes: the strategy's candidate predicate still admits only uptrend/range. The flags can suppress a reason in the evaluator but cannot change the strategy's eligibility. They are misleading as behavior switches.
- A `NoTrade` record is generated for every non-entry bar, not just for a previously identified opportunity. `RejectionsByRegime` counts those no-entry decisions by regime; it does not count rejected opportunities or reasons.
- Structured reason codes are retained on each decision, but the CLI reports neither counts by reason nor a representative decision explanation. The brief explicitly asks to measure why opportunities are declined.
- `PoorRiskReward` and risk/account reasons can appear on bars that had no candidate, as described above.
- Decisions made while in a position are recorded as `Hold`/`ExitLong`, but order rejection, cancellation, expiry, partial fill, and protection status are not converted into linked structured execution decisions.

## 6. Position sizing and risk controls

For an allowed, non-inverse instrument and valid prices, `OracleRiskManager.Assess`:

1. Reads `Account.BalanceFree(instrument.QuoteCurrency)` and rejects absent/nonpositive funds.
2. Places a theoretical stop at `Close - ATR * StopLossAtrMultiple` (default 2 ATR) and rounds stop and target through the instrument.
3. Computes rounded stop risk per unit as `(Close - roundedStop) * instrument.Multiplier`.
4. Computes risk budget as `freeQuoteBalance * RiskPerTradePercent / 100` (default 0.5%) and risk quantity as `riskBudget / riskPerUnit`.
5. Caps quantity by remaining max position size (default 0.02 units), remaining exposure (default 1,000 quote units divided by close notional per unit), and free quote balance divided by notional per unit; rounds through `Instrument.MakeQuantity`.
6. Rejects nonpositive rounded quantity and verifies rounded notional against exposure and free balance.

The strategy supplies current position quantity and mark-close notional for its configured market; it also checks simultaneous positions, open orders, cooldown after consecutive losing closes, and account availability. `MaximumSimultaneousPositions=1`, `MaximumOpenOrders=3`, loss streak threshold 2, and cooldown 10 bars are the defaults. Central BYTEX `OrderPolicy` remains in the path, but the CLI constructs a default runtime and does not configure drawdown, daily-loss, account-level exposure, or other `RiskLimits`.

Risk-sizing weaknesses:

- With the demo's $1,000,000 free USDT, the default 0.5% budget is $5,000. The separate 0.02 BTC and $1,000 exposure caps dominate for a roughly $50,000 instrument: the theoretical risk size can be far above the allowed quantity. The advertised risk-per-trade percentage therefore does not determine the sample trade size. At a 2-ATR stop, a $1,000 notional cap may risk only a few dollars, not 0.5% of the account. The implementation lacks a test that varies account equity and confirms the intended risk fraction binds.
- Sizing uses the signal bar's close and stop distance, while the market entry can fill on a later bar at a gap-adjusted price. The stop may then be nearer, farther away, or already crossed; actual loss can exceed the calculated risk. Fees, spread, slippage, and gap risk are not included in the budget.
- `Assess` itself does not reject stale or insufficient-history features; the strategy happens to gate its call on sufficient data/candidacy and the evaluator rejects stale data. Direct consumers of this public helper could receive an allowed sizing result for stale/incomplete-but-price-valid features.
- It rejects inverse instruments but does not explicitly restrict other derivatives/account models. It uses quote free balance and quote-like notional assumptions; those may not match settlement/margin requirements for every non-inverse instrument.
- If `MakeQuantity` rounds a positive computed quantity down to zero, the returned reason is `AccountUnavailable`, even when funds are available. The enum has no quantity-below-increment reason. Inverse instruments also map to `InvalidPrice`, which is not the reason.
- Stops are derived from the prior close, not the actual average entry fill; no dynamic adjustment after partial fills or gaps occurs in strategy code.
- The original vision's daily loss restrictions, drawdown-aware risk reduction, trailing stops, and risk reduction in high volatility are absent. High volatility is rejected, not traded smaller.

## 7. Bracket orders and lifecycle

For an entry, the strategy builds `OrderFactory.BracketOrder` with a market buy, stop-market loss exit, and limit take-profit; both exits are reduce-only. The entry is linked to the exits, which are linked to each other; the take-profit uses the factory's default post-only setting. `Validate` forces `ManageContingentOrders=true`, and BYTEX's strategy runtime manages OTO activation and OUO exit resize/cancel behavior on fill/cancel/reject events.

For an open long, the strategy checks regime/directional adversity, sends `CancelAllOrders`, then `CloseAllPositions(... reduceOnly: true)` and records an exit. On stop it similarly sends cancel and reduce-only close commands. `OnPositionOpened` maps the pending entry regime to a position; `OnPositionClosed` records realized P&L/duration and updates the consecutive-loss cooldown. Entry denial/rejection clears the pending regime when the cached order is not reduce-only and logs a warning.

The simulator/framework does some contingency management, but strategy-level failure safety is incomplete:

- No custom `OnOrderFilled`, `OnOrderCanceled`, `OnOrderExpired`, `OnOrderCancelRejected`, `OnOrderModifyRejected`, or `OnOrderUpdated` logic confirms that an entry filled, the exit pair remains active, or a cancellation succeeded. A submitted `EnterLong` decision can remain recorded as such after denial/rejection; the failure is only a log.
- A rejected/denied stop or target is reduce-only, so the strategy's rejection callback does not close or halt the position. The framework's OUO management can cancel the linked exit when one closes/rejects. That can leave an open position without either protective child; no fallback market close, risk halt, or explicit unprotected-position state is implemented.
- `CancelAllOrders` and a close order are requested in sequence without waiting for cancel confirmation. Reduce-only is a useful safeguard, but a live asynchronous venue can reject/partially fill either operation; no retry/escalation path is present.
- There is no direct partial-fill test for entry quantity, exit resize/cancel, or protective order activation. The framework's contingency manager is relied on but is not exercised by ORACLE tests.
- `OnStop` submits cleanup commands but does not await acknowledgements or assert flat/no-orders. The successful backtest demo ends flat, but this is not proof that all live/paper shutdown paths finish flat.

This is suitable only as a constrained backtest/paper example until order failure and shutdown behavior are explicitly tested. The comment/docs do not prevent the class from being instantiated by another runtime environment.

## 8. Decision history and memory

`OracleConfig.MaximumDecisionHistory` defaults to 2,000 and validates to at least 1. `Record` appends one `OracleDecisionRecord` per non-revision bar when instrument data is available, then removes index 0 when over the cap. `OnReset` clears the detector, decisions, trades, regime map, cooldown, and sequence. IDs combine strategy ID, bar event timestamp, and an incrementing sequence.

The decision list is bounded by count, not byte size; each record includes allocated evidence/reason lists and strings. Removing from index 0 is O(capacity) per new record after the cap is reached. More importantly, `_closedTrades` has **no bound** and appends every closure indefinitely, so a long-running paper/live instance is not memory-bounded overall. The regime-to-position dictionary is removed on normal close, but can retain stale entries if a close event is missed.

`RejectionsByRegime` only scans the retained decision window. For 5,000 bars, the CLI retained 2,000 decisions; therefore its “retained no-trade decisions” counts are not lifetime totals. It outputs no reason-code counts.

## 9. Backtest setup, output, and investigation of -82.20 USDT

### Setup and assumptions

`backtest-oracle [positive-bar-count]` defaults to 5,000 one-minute bars. `TestData.RandomWalkBars` uses seed 7, starts at 50,000, and a fixed 2025-01-01 timestamp. Each bar uses a random close drift of `(NextDouble() - 0.48) * price * 0.002`, random high/low excursions up to 0.1% of price, and volume from 1 to 11 units. It is synthetic, short, one-seed data, not historical validation.

One materialized `Bar[]` is passed to two separate engines. Both use the same BTC/USDT spot instrument, same candle series, 1,000,000 USDT and 10 BTC starting balances, same venue, fees, bar execution, and simulator defaults. The baseline is `EmaCross` fast 10/slow 30 with fixed 0.02 BTC. ORACLE is capped at 0.02 BTC and $1,000 exposure but has additional risk-based sizing. The data/cost/execution assumptions match; position/risk behavior is not a controlled equal-risk comparison.

The CLI does not override venue execution settings:

- Bar execution is `OhlcPath`.
- Available-size filling is enabled with the simulator's default 10% bar-volume share.
- No custom fee model is configured; `MakerTakerFeeModel` uses the instrument's 0.1% maker and 0.1% taker rates.
- The default fill model uses deterministic seed 42, limit/stop touch fill probability 1, and market slippage probability 0.
- Contingent orders are enabled by default.
- No external feed, spread/book, latency, market impact, or funding module is supplied.

The venue sees each bar before the strategy's bar handler. In the normal one-bar-per-candle stream, the market order submitted from that bar's close cannot fill against that already-processed bar; it waits for subsequent data. The ORACLE integration test asserts a fill timestamp after the entry decision timestamp. This is good protection against the straightforward same-bar close-fill look-ahead. It does not test bar revisions, equal timestamps/duplicate bars, gaps, or how the simulated OHLC path represents intrabar order after a next-bar entry.

### Reproduced 5,000-bar results

Command run during this review:

```bash
dotnet run --no-build --project examples/Bytex.Examples -- backtest-oracle 5000
```

The reproduced values matched the earlier output:

| Metric | ORACLE | EMA cross baseline |
|---|---:|---:|
| Closed positions/trades | 62 | 86 |
| Winners / losers | 33 / 29 | 19 / 67 |
| Win rate | 53.2% (53.23% in ORACLE's detail line) | 22.1% |
| Net realized/total P&L shown by engine | -82.19894366 USDT | -127.719542 USDT |
| USDT commissions | 124.00388647 | 181.766742 |
| Maximum drawdown | 83.50861685 USDT (0.01% rounded) | 131.8712796 USDT (0.01% rounded) |
| Profit factor | 0.47 | 0.46 |
| Expectancy | -1.33 USDT/trade | -1.49 USDT/trade |
| Average holding time | 00:33:55.1612903 | 00:35:14.6511627 |

Both runs ended with zero open positions. There were no BTC-denominated commissions in the report.

### Commission semantics and unavailable figures

The CLI and `docs/concepts/oracle.md` call ORACLE's `PositionClosed.RealizedPnl` “ex-fees” / say it excludes commission. That is wrong for this run:

- `TestData.BtcUsdt` is a spot pair whose default settlement currency is its quote currency, USDT.
- BYTEX `Position.Apply` subtracts a fill commission from `Position.RealizedPnl` when commission currency equals settlement currency (`src/Bytex.Core/Model/Positions/Position.cs`, commission application).
- The `PositionClosed` event forwards that realized value (`src/Bytex.Core/Engines/OrderCoordinator.cs`).
- The run reports all 124.00388647 commission in USDT. `OracleStrategy.OnPositionClosed` stores the event's realized amount; the CLI sums those records.

Thus `-82.19894366` is the commission-inclusive result, not a pre-fee loss to subtract commissions from again. The aggregate pre-commission price P&L is derivable as `-82.19894366 + 124.00388647 = +41.80494281 USDT`, assuming the run's only such cost is the reported USDT commissions (true for the configured spot run: no funding/modules or other charges are configured). The sign change shows that the 124.00 USDT commission exceeded the aggregate 41.80 USDT pre-fee result. Fees are therefore sufficient to explain why this sample's net result is negative; that does not prove the strategy has an underlying edge.

The baseline's aggregate pre-commission result is similarly `-127.719542 + 181.766742 = +54.047200 USDT`. It had 12.24225719 USDT more pre-fee aggregate P&L than ORACLE, but paid 57.76285553 USDT more fees, leaving its net result 45.52059834 USDT worse. This observed difference is compatible with ORACLE's lower turnover/costs on this sample; it does not validate future outperformance.

**Not available from the reproduced CLI output:**

- Separate gross-profit and gross-loss sums (positive and negative trade totals before commissions).
- Average winning trade and average losing trade.

The backtest result API has trade-level/average fields (`TradeStatistics.AverageWinner`, `AverageLoser`, and per-position report rows), but this in-memory CLI prints only a summary and does not save those rows or print those averages. The ORACLE custom summary reports total realized P&L, counts, win rate and a rounded profit factor; the latter is calculated from already commission-adjusted position P&L here and cannot recover separate pre-fee gross totals. No exact trade-level report was available to this review. These values are deliberately not estimated.

The `ex-fees` label is doubly misleading: the `OracleClosedTrade.RealizedPnl` record and `OraclePerformanceSummary.RealizedPnl` are copied/summed from `PositionClosed.RealizedPnl`, so their values are also commission-inclusive in this run. Correct the CLI and documentation before relying on its displayed metrics.

### Cause and interpretation

The deterministic evidence indicates:

- **Fees:** the decisive modeled cause of the aggregate sign change. Commissions are about 2.97 times the aggregate pre-fee profit on this path.
- **Strategy and synthetic path:** ORACLE's realized price performance before commissions was positive but modest on this one short random path. Its entries/exits, stop/target behavior, and the sampled price path determine that number; the report cannot isolate each contribution without trade-level attribution.
- **Execution assumptions:** no modeled market slippage or spread is configured, so the result is not being made negative by explicit slippage in this run. The deterministic OHLC path and simplified intrabar/liquidity model still influence fills, and real execution could be worse. They are not evidence that the actual execution would match.
- **Baseline:** ORACLE's net loss is smaller and drawdown lower on this exact run, primarily consistent with paying fewer fees, while the baseline had higher pre-fee P&L. Both are net losers after the configured costs.
- **Synthetic-market limitations:** a fixed-seed, roughly 3.5-day generated random walk is not representative of a broad set of regimes, market microstructure, or out-of-sample behavior. It cannot establish an edge, robustness, or a meaningful performance ranking.

The last 2,000 retained decision records show 28 no-trade decisions in `StrongUptrend`, 140 in `StrongDowntrend`, and 797 in `LowVolatility`; those are truncated-history counts, not counts across all 5,000 bars or declined opportunities by reason.

## 10. ORACLE-specific tests reviewed

All six tests are in `tests/Bytex.Backtest.Tests/OracleStrategyTests.cs`:

1. `ClassifierIdentifiesTrendRangeAndVolatilityExtremes` — classifies a synthetic strong uptrend, range, high volatility, low volatility, insufficient-data case, and stale-data case. It does **not** test strong downtrend or threshold boundaries.
2. `RegimeChangeRequiresConfiguredConfirmationBars` — confirms an initial uptrend is immediate, one low-volatility candidate bar retains the old regime, and the second confirms the change. It does not test an interrupted candidate or uncertain transition.
3. `SignalAndOpportunityRejectConflictingOrStaleEvidence` — uses bullish EMA and bearish RSI evidence to assert conflict, then checks stale-data and conflict reasons. It does not test bullish/bearish agreement, agreement/confidence cutoffs, or most rejection codes.
4. `RiskSizingRespectsExposureAndPositionCapsAndRejectsMissingFunds` — verifies a $500 exposure cap yields quantity 5 at price $100, risk/reward rounding, and a missing account rejection. It does not exercise the position-size cap, actual percentage-risk sizing, insufficient-but-nonzero funds, below-increment quantity, inverse/derivative handling, stale/incomplete input, fees, or loss/drawdown controls.
5. `AnalyticsSummarizeNetResultsAndDurations` — aggregates three hand-authored realized amounts, counts wins/losses, computes profit factor and average known duration, and groups by regime. The test name says “Net” but does not model fees. It does not test empty history, no-loser/no-winner denominators, breakeven counts, drawdown, actual backtest-derived values, fees, or baseline comparison.
6. `StrategySubmitsLongEntryOnlyAfterIndicatorsWarmUpAndFillsOnLaterBar` — sends 100 deterministic rising bars through `SimHarness`, asserts an entry decision, a fill whose event timestamp is later than the decision, and a closed trade. It does not assert exact fill time/price, bracket-child status, stop/target outcome, signal exit, rejection/denial, partial fill, cancel/reject races, duplicate prevention, cooldown, reset determinism, or shutdown flatness with working orders.

The test-project reference makes these integration tests straightforward, but also makes `Bytex.Backtest.Tests` build/reference the examples executable and its transitive dependencies rather than testing an isolated ORACLE library. This is acceptable for the current example layout but adds coupling and build scope.

## 11. Bugs, risks, and incompleteness

### High priority

1. **False fee labelling:** `Program.cs` labels the custom P&L “ex-fees,” and `oracle.md` says `PositionClosed.RealizedPnl` excludes commission. Both are false for this USDT spot run. It could lead readers to subtract fees twice or misread the result.
2. **No safe response to loss of protection:** stop/target rejection is only logged; no fallback close or halt exists. With linked OUO legs, a rejected child can cause its sibling to be canceled. The position can remain open unprotected.
3. **Risk percentage is overridden by tiny caps in the demo:** the $5,000 risk budget on $1M equity is usually far larger than the $1,000 exposure / 0.02 BTC limits. The strategy is not demonstrating a meaningful 0.5%-risk sizing result. Its stop-risk budget is also not based on eventual fill, fees or gaps.
4. **No engine-level loss/drawdown guard in the demo:** the CLI uses default `OrderPolicy` limits, with no configured daily-loss or drawdown response, despite the brief asking for drawdown-aware controls and the audit recommending explicit engine-level safeguards.
5. **Misleading rejection reasons:** zero risk/reward is passed on non-candidate bars, so `PoorRiskReward` is reported without a measured candidate risk/reward. A zero rounded quantity is misreported as `AccountUnavailable`.
6. **Fee-adjusted metrics are not fully defined/reported:** total commission is printed, but no per-trade gross/fee breakdown, average winner/loser, or per-reason counts are printed. Documentation currently misstates the commission treatment.

### Medium priority

7. **Volatility mode switches do not alter entry behavior:** high/low rejection flags do not make those regimes eligible. High volatility is always excluded by the candidate predicate, contrary to the brief's “tighten eligibility/reduce size” mode; low-volatility compression/expansion is not implemented.
8. **Risk manager has an incomplete standalone contract:** `Assess` can accept stale or insufficient features if called outside this strategy. It assumes quote-balance/notional semantics for any non-inverse instrument, and does not model fee reserve, stop-gap loss, spread or margin. Current strategy checks mitigate some but not all conditions.
9. **Decision attribution is incomplete:** records lack explicit risk-reward/risk budget, signal strength, structured active/candidate regime, configuration snapshot, and order/fill identifiers/outcomes. The CLI does not present per-decision regime/confidence/agreement/risk/reason/execution explanations requested by the brief.
10. **History only partly bounded:** decisions are count-limited at 2,000 (with O(n) oldest-row removal); closed trades are unbounded. Regime counts refer only to retained decisions.
11. **No live-runtime guard:** documentation cautions against unattended live trading, but the strategy has no environment check preventing its use in a live runtime. Given the missing order-failure safeguards, treat it as backtest-only until explicitly reviewed for another environment.
12. **No multi-run/out-of-sample evidence:** one fixed synthetic path and one baseline comparison are insufficient to characterize regimes or validate parameter choices.

### Lower priority / documentation

13. The Phase 1 audit's section 11 still says its anticipated file list “is not authorization” even though its post-audit section later records approval; this is historically understandable but internally awkward.
14. `OracleAnalytics` and the test name use “realized/net” concepts without documenting the settlement-currency commission behavior. Breakeven trades are included in the win-rate denominator but no breakeven count is returned by ORACLE's own summary.
15. Closed-trade regime attribution falls back to `Uncertain` if the entry-regime mapping is missing, with no explicit diagnostic. State is not persisted across strategy restart.

## 12. Look-ahead and determinism

**Look-ahead:** For the normal one-bar-per-candle flow, the design is sound against the simplest same-bar fill bias: indicators are read from the current bar, the simulator processes the bar before dispatching it to the strategy, and the strategy's new market order cannot match against that processed bar. A deterministic integration test checks that a fill event timestamp is later than the decision timestamp. Still untested are gaps between signal close and next fill, intrabar stop/target sequence, same-timestamp data ties, and bar revisions. Stop distance/sizing anchored to the prior close creates risk-model error even without look-ahead.

**Determinism:** The synthetic generator uses seed 7 and fixed start time; calculations and strategy scores use decimal; strategy decision IDs use strategy ID, event timestamp, and a sequence. The simulator's default fill model uses a fixed seed and default probabilities of 1/0, so its randomness is effectively inactive for this configuration. The repeated 5,000-bar run reproduced the same trade counts and metrics. The printed run ID and elapsed time vary, and no ORACLE test explicitly asserts replay-identical decision/order/result sequences. Reproducibility is therefore demonstrated for this local run, not asserted as a cross-runtime guarantee.

**Security/environment:** The ORACLE implementation adds no external dependency, credential handling, or network call. It does not enforce a backtest-only runtime boundary; the class can be loaded by another BYTEX host, while the documentation merely warns against unattended live trading. The original Phase 1 audit also notes that strategy assemblies run in-process and are not sandboxed. No security scanner or separate security review was run as part of this engineering review.

**Test record:** The implementation turn recorded `dotnet test tests/Bytex.Backtest.Tests/Bytex.Backtest.Tests.csproj` passing 1,009 tests and the ORACLE filter passing all six tests. Tests were not rerun for this read-only review; the 5,000-bar CLI reproduction above was run during this review.

## 13. Fit against the original ORACLE product vision

**Supported in prototype form:** Strategy SDK integration; all six named regime labels; simple evidence-based scoring; a no-trade action; deterministic decimal risk calculation; a long-only strategy; entry bracket and reduce-only close requests; bounded decision history; basic closed-trade/by-regime aggregates; a reproducible synthetic CLI comparison.

**Not yet supported or substantially incomplete relative to the brief:**

- The central vision was adaptive market intelligence rather than a generic indicator bot. Current behavior is a conventional EMA/ADX/RSI/Bollinger rule set with hand-set thresholds and no validated confidence model.
- Trend handling lacks pullback/continuation confirmation and an overextension filter. Range behavior lacks robust support/resistance or breakout failure confirmation. High volatility is only rejected; low volatility has no compression/expansion setup.
- Risk does not include trailing stops, daily loss restrictions, drawdown-aware size reduction, or tested repeated-loss cooldown. It has no demonstrated portfolio-level exposure calculation beyond its one market.
- Execution has no tested partial-fill/rejection/cancellation protection recovery, complete order/position state audit, or proven shutdown-flat guarantee.
- Analytics omit exact gross wins/losses, average wins/losses, exposure, time in/out of market, reason-code totals, and an in-product baseline metric object. The console does not show the promised market-state/risk/reason/executed-order walkthrough.
- Documentation is a single concepts page, not the requested README/product overview/configuration/test/security/backtesting package with diagrams and example outputs.
- Validation uses only one synthetic seed and a short period; no historical dataset, multiple regime scenarios, out-of-sample or walk-forward analysis is present.
- The test suite is only six ORACLE tests and misses most explicit acceptance cases from the brief.

**Conclusion:** ORACLE Phase 2 is a coherent, working **starter strategy demonstration**, not yet the complete ORACLE intelligence product described in the original brief and not competition-ready on evidence currently available. It should not be represented as a proven adaptive or profitable system.

## 14. Prioritized corrections and improvements

1. **Correct performance semantics first.** Replace the “ex-fees” CLI/docs wording with the actual fee-inclusive meaning for this instrument; explicitly define settlement-currency commissions, trade-level net/gross formulas, and whether non-settlement-currency fees are converted or excluded. Add tests against actual simulated fills and account results.
2. **Make protective-order failure safe.** Track bracket parent/children and partial quantities; on stop/target denial, rejection, expiry, or cancel failure, immediately enter a defined safe state (for example retry/fallback reduce-only close and halt new entries), and do not claim flat until confirmed. Test each lifecycle outcome and shutdown with pending orders.
3. **Make sizing reflect intended risk.** Align starting balance, max position and exposure caps with the declared risk percentage; show the actual planned loss at the rounded stop; include fee reserves and document/gate gap risk. Recalculate or reject after the actual entry fill if its price invalidates the risk bound. Test risk-budget scaling and each cap independently.
4. **Fix no-trade attribution.** Evaluate risk/reward only for a valid candidate with computable stop/target; use precise reason codes for lot-size and unsupported instruments; separate “no signal/opportunity” from “candidate rejected”; add lifetime/retained counts by reason with clear retention semantics.
5. **Add central account protections in the demo.** Configure documented `OrderPolicy.RiskLimits` for loss/drawdown/exposure/position/order ceilings and verify that the strategy complements rather than bypasses them.
6. **Complete or narrow the volatility claims.** Either implement/test smaller high-volatility sizing and a qualified low-volatility expansion setup as requested, or explicitly mark these regimes as excluded and remove ineffective configuration switches.
7. **Expand lifecycle and risk tests.** Cover strong downtrend and classifier boundaries; bullish/bearish/conflicting signal formulas; every no-trade reason and confidence/RR boundary; zero/rounded quantity, account size, position/exposure/order caps, cooldown, and invalid/stale data; entry/exit/partial fill/rejected stop-target/cancel failure/duplicate signal/reset/shutdown.
8. **Make analytics auditable.** Persist/export position/fill-level results and report gross positive/negative P&L, fees, net P&L, average winners/losers, breakevens, drawdown, exposure/time-in-market, regime and rejection-reason metrics. Never derive unavailable values from rounded PF.
9. **Improve validation.** Preserve this fixed-seed smoke test, then test multiple synthetic regimes, fee sensitivity, realistic spread/slippage/latency/fill settings, and permitted historical data with an out-of-sample/walk-forward split. Record provenance/config/version and rerun baseline with identical costs and an explicitly stated risk comparison.
10. **Complete the product/demo documentation and safety posture.** Add a focused ORACLE README/configuration reference/architecture and decision-flow diagrams, verified outputs, known limitations, and a runtime-scope warning or guard. Make the CLI show representative decision/execution traces without leaking account-sensitive data.
11. **Bound all long-lived state and clarify reset behavior.** Cap or stream closed-trade history, avoid O(n) front removal if the retained history grows, and persist or explicitly reset any cooldown/regime state across runtime restarts.

No fixes, additional features, or Phase 3 work were started as part of this review. Approval is required before proceeding.

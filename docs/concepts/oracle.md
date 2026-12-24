# ORACLE example strategy

ORACLE is a deterministic, long-only C# strategy example in
[`examples/Bytex.Examples/Oracle/`](../../examples/Bytex.Examples/Oracle/).
It exercises the BYTEX strategy, indicator, order, and backtest APIs. It is a
backtest demonstration, not investment advice, a validated trading system, or
a recommendation for live execution.

## Architecture and decision flow

`OracleStrategy : Strategy<OracleConfig>` registers EMA, ADX, ATR, RSI, and
Bollinger Band indicators for one configured candle series. Each completed,
non-revision bar follows this path:

1. Build a feature snapshot and reject invalid, incomplete, future-dated, or
   stale data.
2. `OracleRegimeDetector` classifies trend, range, volatility, or uncertainty
   and requires consecutive bars to confirm a change between valid regimes.
3. `OracleSignalAnalyzer` scores weighted EMA, RSI, and Bollinger evidence.
   The score and confidence are deterministic heuristics, not probabilities.
4. `OracleOpportunityEvaluator` records signal, regime, freshness, account,
   cooldown, capacity, and risk/reward rejection reasons for an actual entry
   candidate.
5. `OracleRiskManager` rounds a stop and target to instrument precision and
   sizes the long using free quote balance, stop distance, and position,
   exposure, and cash caps.
6. The strategy submits a market-entry bracket with a stop-market loss leg and
   limit target leg. Adverse evidence requests cancellation and a reduce-only
   exit. A protective-leg denial, rejection, expiry, or failed cancel/modify
   latches entries off and requests a reduce-only recovery exit.

The strategy retains bounded decision and closed-trade histories. The CLI
reports counts by regime and rejection reason over the **retained** decisions,
not lifetime totals. A protective-order recovery request is best effort: the
venue can reject or fail to execute it, and shutdown commands are asynchronous.
This behavior is not a live-order safety guarantee.

## Configuration

`OracleConfig` requires a matching `MarketKey` and `CandleSeries`. It exposes
indicator periods, regime thresholds, signal weights, minimum confidence,
agreement and risk/reward, maximum data age, and independent decision/trade
history limits. `OracleRiskParameters` controls risk percentage, ATR stop and
target multiples, maximum base position and quote exposure, position/order
limits, and consecutive-loss cooldown. `MaximumSimultaneousPositions` is an
upper bound, but this implementation also requires that there be no open
position on the market before entering. ORACLE therefore does not pyramid: its
effective maximum is one position, and another strategy's open position on the
same market blocks a new ORACLE entry.

Example CLI run configuration is
[`examples/configs/backtest-oracle.json`](../../examples/configs/backtest-oracle.json).
It uses the importable provider and the `OracleConfig` JSON payload. To run it,
generate matching catalog data with
`dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000`,
make the built `Bytex.Examples` assembly and its dependencies available to the
CLI plugin loader, then run:

```bash
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config examples/configs/backtest-oracle.json
```

The shorter in-memory example uses the same typed config directly and needs no
plugin installation or external data:

```bash
dotnet run --project examples/Bytex.Examples -- backtest-oracle
dotnet run --project examples/Bytex.Examples -- backtest-oracle 10000
```

## Risk and order handling

Sizing is anchored to the signal bar's close, rounded stop, and free quote
balance. The reported estimated risk is quantity multiplied by rounded stop
distance and instrument multiplier; it excludes commissions, spread, slippage,
gaps, and any difference between signal close and eventual entry fill.
Position-size, quote-exposure, and cash caps can reduce quantity below the
configured risk budget. The demo's fixed 0.02 BTC and 1,000 USDT caps usually
bind before its 0.5% risk budget on the 1,000,000 USDT starting account.

Risk sizing is supported only when the instrument has valid base, quote, and
settlement currencies, is non-inverse, and settles in its quote currency.
Quote balance and the calculated per-unit risk then use the same currency.
Inverse instruments, missing currency definitions, and instruments whose
settlement currency differs from quote are rejected; ORACLE performs no FX
conversion. The included BTC/USDT spot instrument meets these assumptions.
Risk estimates for other contract, margin, or settlement models require a
separately validated sizing implementation.

These are strategy-level limits, not the shared account-level
`OrderPolicy`/`RiskLimits`. The in-memory demonstration does not configure
account loss or drawdown limits; a host must set those independently. The
reviewed instrument, settlement, margin, fee, liquidity, and venue behavior
must still match the selected host's account limits.

The entry and exits are asynchronous orders. Protective-order failure triggers
a fail-closed entry latch and a reduce-only recovery request, but this example
does not prove cancellation acknowledgement, fill completion, flat-on-stop, or
protection recovery across live venue races. Do not use it for unattended live
trading.

In the backtest, the venue matches existing orders against each bar before the
strategy receives that completed bar. ORACLE therefore submits its market entry
after the signal bar's matching pass; it can fill only on a later matching
event. `OhlcPath` walks each bar from open to the nearer high/low extreme, then
the other extreme, then close. This deterministic path is a simulation
assumption, not the unknowable tick sequence inside a real candle. Bracket legs
can become eligible during the simulated path after an entry fill. Actual
execution, gaps, spread, order-book liquidity, latency, partial fills, and venue
contingency semantics can differ.

## P&L semantics and benchmark reproduction

Run the reproducible 5,000-bar comparison:

```bash
dotnet run --project examples/Bytex.Examples -c Release -- backtest-oracle 5000
```

The generator uses seed 7, a fixed start timestamp, and synthetic random-walk
minute bars. Both strategies receive the same bars, instrument, venue,
starting balances, and fee model, but their sizing rules differ. The baseline
uses fixed 0.02 BTC; ORACLE is risk- and cap-limited. This is a workflow smoke
test on one synthetic path, not historical validation, an equal-risk
comparison, or evidence of profitability. Keep the printed fee-inclusive
result; negative net P&L is not hidden or reframed as a gross result.

For this spot example, `PositionClosed.RealizedPnl` includes commissions
charged in the position's settlement currency (USDT). The CLI separately
reports USDT commissions, net realized P&L, and estimated pre-commission price
P&L (`net realized + USDT commissions`). That gross estimate is specific to
this run's USDT-only fees and absence of funding or other adjustments. Fees in
other currencies are not converted into USDT; consult the engine's per-currency
report. The additional ORACLE analytics use only retained closed trades and
therefore are not lifetime statistics when history has been capped.

Recorded result for the default seed and 5,000 bars:

| Metric (USDT unless stated) | ORACLE | EMA cross baseline |
|---|---:|---:|
| Closed positions | 62 | 86 |
| Winners / losers | 33 / 29 | 19 / 67 |
| Win rate | 53.2% | 22.1% |
| Price P&L before commissions | +41.80494281 | +54.04720000 |
| Net realized P&L after commissions | -82.19894366 | -127.71954200 |
| Commissions | 124.00388647 | 181.76674200 |
| Maximum drawdown | 83.50861685 | 131.87127960 |
| Profit factor | 0.47 | 0.46 |

These are reproducible observations from one synthetic path, not a forecast or
an out-of-sample result. The negative net P&L is reported as measured; the
positive pre-commission price P&L is not evidence that fees can be ignored.
The benchmark uses a fixed seed and input series, so strategy performance
metrics reproduce under the same runtime and engine behavior. Backtest run IDs
and elapsed-time measurements are generated per execution and are expected to
vary.

## Tests

Focused ORACLE tests:

```bash
dotnet test tests/Bytex.Backtest.Tests/Bytex.Backtest.Tests.csproj --filter FullyQualifiedName~OracleStrategyTests
```

Complete deterministic/offline suite:

```bash
dotnet test
```

## Known limitations

- The strategy supports only long entries in confirmed uptrends and ranges.
  Strong downtrends, high volatility, low volatility, uncertainty, and
  contradictory evidence do not open positions. There is no adaptive
  high-volatility sizing or low-volatility breakout/expansion setup.
- Confidence is a hand-set heuristic without calibration or out-of-sample
  evidence; thresholds are examples, not fitted parameters.
- Risk is estimated before entry and does not model fee reserve, gap loss,
  order-book spread, market impact, or live margin/settlement details.
- Order-failure recovery and shutdown are requests, not guarantees. Lifecycle
  races, partial fills, cancel acknowledgement, and venue-specific bracket
  semantics require separate tests before any non-backtest use.
- State, cooldown, and histories are not persisted across strategy restart.
- One fixed-seed synthetic run cannot establish robustness, edge, or expected
  real-market performance. Use permitted historical data, multiple regimes,
  fees/slippage sensitivity, and out-of-sample analysis for any research claim.

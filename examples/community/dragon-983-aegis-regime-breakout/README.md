# Aegis — Regime-Aware Breakout

Aegis is a configurable, long-only spot breakout example for BYTEX Engine
1.0.1. It combines a prior-range breakout with trend and volatility filters,
then uses the same ATR-adjusted stop for position sizing and position
protection. It is an educational strategy, not investment advice; no
profitability is claimed.

## Strategy

The document uses the Engine's V2 JSON strategy format. It evaluates one-minute
BTCUSDT spot bars on the `SIM` venue. The submitted backtest uses deterministic
synthetic data; it is not exchange history and its results are not evidence of
live performance.

### Entry

On a closed bar, Aegis buys only when all of these are true:

1. The close crosses above the high of the previous `lookback` bars. The range
   excludes the current bar so its high cannot make the breakout impossible.
2. The fast EMA is above the slow EMA.
3. ADX is above its configured floor.
4. ATR as a percentage of the close is below the configured ceiling.
5. The losing-trade cooldown has elapsed and the strategy has no open position
   on this instrument.

The selected instrument is spot, so the document deliberately has no short
entry. `onlyWhenFlat`, the document's position gate, and the runtime's
one-position policy prevent repeated or concurrent entries.

### Data readiness

The document evaluates completed one-minute bars. The range does not publish
until its lookback is available, indicators publish only after initialization,
and the cross condition stays false without both input values. Missing
warm-up values therefore do not create an entry. The catalog-aware validation
command checks the configured instrument and data coverage; this run used
valid generated bars and did not test malformed source records.

### Exits

- Initial protective stop: prior range low minus `stopAtrMultiple` times ATR.
- Profit target: `targetR` times the entry-to-stop risk distance.
- Trailing protection: move the stop to breakeven after `trailAfterR` R.
- Time exit: close after `timeStopBars` bars.
- Trend exit: close when the fast EMA crosses below the slow EMA.
- End of test: the backtest configuration requests an explicit paper close of
  any remaining position.

`risk.exit` owns the protective stop and target. The strategy order's sizing
stop is the very same computed stop price, so `riskPercent` measures the
entry-to-protection distance rather than an unrelated estimate. The configured
notional and free-balance ceilings further cap that size. A stop is not a
guaranteed maximum loss: gaps, fees, slippage and partial fills can increase
losses.

## Parameters

| Parameter | Default | Purpose |
| --- | ---: | --- |
| `lookback` | 20 bars | Prior price range used for the breakout and stop anchor. |
| `fastEma` / `slowEma` | 20 / 50 bars | Directional trend regime and trend-reversal exit. |
| `adxPeriod` / `adxFloor` | 14 / 20 | Require directional strength above the floor. |
| `atrPeriod` / `maxAtrPercent` | 14 / 3% | Measure volatility and reject ATR/close above the ceiling. |
| `stopAtrMultiple` | 1.5 | ATR distance below the prior range low. |
| `riskPercent` | 0.5% | Balance risk budget used to size to the stop, before caps. |
| `maxNotional` | 5,000 USDT | Per-entry estimated notional ceiling. |
| `maxBalancePercent` | 10% | Per-entry estimated share of free quote balance. |
| `targetR` | 2 | Profit target in multiples of initial stop risk. |
| `trailAfterR` | 1 | Profit threshold at which the stop moves to breakeven. |
| `timeStopBars` | 240 | Maximum hold duration in one-minute bars. |
| `cooldownBars` | 10 | Bars to wait after a losing exit before another entry. |

The backtest configuration also enables Engine order-policy limits: one open
position, at most four working orders, 10,000 USDT exposure, 2,000 USDT loss
per UTC day, and 5,000 USDT drawdown from the start. The order policy is not
bypassed. Simulated fills use the instrument's configured maker/taker fees
(0.1% each) and one-tick market slippage on every market fill.

## Reproduce

Requirements: .NET 10 SDK and the repository checkout. Run commands from the
repository root. The generator below writes a local catalog and does not
contact an exchange or use credentials.

```bash
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dragon-983-aegis-regime-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dragon-983-aegis-regime-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dragon-983-aegis-regime-breakout/backtest.json --output ./reports/aegis
```

`write-sample-catalog` uses the example generator's fixed default seed `7` and
start price `50000`; it produces 5,000 synthetic one-minute BTCUSDT spot bars
from 2025-01-01 UTC. The input bars cover 2025-01-01 00:01 through 2025-01-04
11:20 UTC. The generated Parquet segment has SHA-256
`8d2e2f1320f93395402d33a58aa51d4eda611dfa825ec61121c12e805019f747`.
No parameter overrides are used. The verified source was BYTEX Engine 1.0.1
at commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`. The engine configuration
pins `runId`, simulator seed, fees, slippage, starting balance and all runtime
risk limits. The report is written under
`reports/aegis/aegis-synthetic-v1/`. The checked-in `result.json` is the Engine
output from this run.

## Recorded synthetic backtest

Results below are the actual Engine 1.0.1 output stored in [`result.json`](./result.json).
They describe this seeded random-walk sample only and must not be interpreted
as real-market performance.

| Metric | Result |
| --- | --- |
| Backtest input | 5,000 synthetic one-minute BTCUSDT spot bars; seed 7 |
| Starting / ending equity | 100,000.00 / 99,786.267507 USDT |
| Total return / maximum drawdown | -0.2137% / 288.93529161 USDT (0.2887%) |
| Closed positions / win rate | 32 / 31.25% (10 winners, 22 losers) |
| Profit factor / expectancy | 0.5724824809550724 / -6.67914040625 USDT per position |
| Fees and slippage | Instrument fees: 0.1% maker/taker; one tick on each market fill |
| Orders | 64 filled and 62 canceled; no denied order records in the saved result |

The checked-in result is the direct report produced by the backtest command.
Re-run the commands above and compare the ordered orders, fills, positions and
equity metrics to verify deterministic replay.

## Limitations

- Only long spot entries are implemented; no short position is possible on the
  configured cash instrument.
- The data is generated, not historical. The model cannot establish out-of-
  sample, exchange-specific or live execution performance.
- ATR stops and engine loss/exposure caps reduce intended risk but cannot
  guarantee a loss ceiling across gaps, adverse fills or market disruption.
- No funding, borrow, taxes, exchange outages or portfolio interaction with
  other strategies is modelled.

# Keltner-ADX breakout

A long-only BTC/USDT spot strategy on one-minute bars. The Keltner band makes
breakouts depend on recent volatility; ADX rejects signals without sufficient
trend strength. These filters aim to reduce range-market entries, not eliminate
false breakouts.

- **Entry:** the close crosses above EMA(20) of typical price `(high + low + close) / 3`
  plus 1.5 × ATR(14), with ADX(14) ≥ 25 and +DI > −DI on that same completed bar.
  Indicators include the signal bar. A rejected crossing is not deferred: another
  crossing is required. No pyramiding or short selling.
- **Size:** spend an estimated 20% of free USDT, capped at 2,500 USDT and 25% of
  free USDT (the 25% cap is redundant at the current 20% size). Quantity is
  rounded to 0.000001 BTC. These are pre-execution notional limits; fill prices and commissions affect actual spend.
- **Protection:** when the exit node attaches to the filled position, place a
  stop-market order 2 × ATR(14) below entry and a limit target 3R above entry.
  ATR is sampled when protection attaches; R is the entry-to-stop distance
  after rounding the stop to the 0.01 USDT price increment. After a bar closes
  at least 1R in profit, trail 1.5 × current ATR below the close. The stop only tightens. Exit after 120
  managed bars if neither protective order closes the position first.
- **Re-entry:** block entries for 10 bar evaluations starting with the first
  evaluation that observes a losing close. Indicators and crossing detection
  keep updating while a position is held.

The ATR stop adapts the exit distance; sizing is balance-based, not a fixed
percentage of account equity at risk. Fees, gaps and simulated execution affect
realized losses.

## Reproduce

Run from the repository root with .NET 10. The recorded Engine source revision is
`0cc833dadc17d5e616a2109f1c7f184541184ab8` (recorded SDK: `10.0.405`).
No plugin or parameter overrides are needed.

The repository's example generator writes 5,000 synthetic minute bars using
`TestData.RandomWalkBars` defaults: **seed 7**, initial price **50,000 USDT**, and
start **2025-01-01 00:00:00 UTC**. The first bar is timestamped 00:01; the last is
**2025-01-04 11:20:00 UTC**. Seed and start price are built-in defaults, not CLI
options. The generator implementation is
[`TestData.RandomWalkBars`](../../Bytex.Examples/TestData.cs) at that revision;
[`write-sample-catalog`](../../Bytex.Examples/Program.cs) selects the SIM BTC/USDT
instrument and one-minute last-price provider bars. The backtest has no date
filter and consumes the entire catalog. Start with an absent or empty
`catalog` directory below; do not append a second copy of the same bars.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./examples/community/shaohuanyoung-keltner-adx-breakout/catalog 5000

dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/shaohuanyoung-keltner-adx-breakout/strategy.json

dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/shaohuanyoung-keltner-adx-breakout/strategy.json --catalog ./examples/community/shaohuanyoung-keltner-adx-breakout/catalog

dotnet run --project src/Bytex.Cli -- backtest --config examples/community/shaohuanyoung-keltner-adx-breakout/backtest.json --output ./examples/community/shaohuanyoung-keltner-adx-breakout/reports
```

Starting balances are **10,000 USDT and 0 BTC** in a SIM cash account. Instrument
maker/taker fees are both **0.1%**. The configuration fixes OHLC-path bar execution,
limit-fill probability 1, slippage probability 0, fill-model seed **42**, zero
latency, available-size fills, and a 10% bar-volume participation limit. Zero
slippage probability disables random slippage; OHLC-path fills can still differ
from the signal price used for sizing. The account uses netting with configured
leverage 1. This is synthetic data, not historical exchange data or evidence of
expected returns.

The generated result is
`examples/community/shaohuanyoung-keltner-adx-breakout/reports/shaohuanyoung-keltner-adx-breakout/result.json`.
Compare it with the submitted `result.json`; keep the submitted output unchanged.
The local `catalog/` and `reports/` directories are ignored. To check repeatability,
run again with `--output ./examples/community/shaohuanyoung-keltner-adx-breakout/reports/repeat`
and compare fills, positions and currency metrics. Wall-clock fields
`runStarted`, `runFinished` and `elapsedSeconds` can differ between runs.

## Submitted backtest results

These figures were checked against the submitted Engine output, including its
fill and position records. The output reports `faultedStrategies: []`. It does
not record the Engine revision, SDK version, document-validation outcome or a
second run; those cannot be verified from this artifact alone. Order quantities
are BTC and prices are USDT per BTC. Percentages and ratios below are rounded.

| Metric | Value |
| --- | --- |
| Period | `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z` (5,000 bars) |
| Orders / Fills | 88 orders (58 filled, 30 canceled) / 58 fills (29 buys, 29 sells) |
| Positions | 29 closed, 0 open (9 winners, 20 losers, 0 breakeven; 31.03% win rate) |
| Starting balance | 10,000.00 USDT, 0.00 BTC |
| Ending balance | 9,891.84045512 USDT, 0.00 BTC |
| Realized P&L (net of fees) | -108.15954488 USDT (-1.08%) |
| Total commissions (0.1% per side) | 115.41433561 USDT |
| Maximum drawdown (Engine USDT equity curve) | 108.15954488 USDT (1.08%) |
| Profit factor / Expectancy (net of fees) | 0.34 / -3.73 USDT per closed position |
| Gross P&L before fees | +7.25479073 USDT |

The included `result.json` is the unmodified Engine output. Gross P&L is sell
notional minus buy notional: **7.25479073 USDT**. Subtracting **115.41433561 USDT**
in commissions gives **-108.15954488 USDT** net P&L. There are 55 taker fills
and 3 maker fills, all charged at 0.1%. Profit factor divides summed positive
net position P&L by the absolute sum of negative net position P&L; expectancy
is net P&L divided by 29 closed positions.

Maximum drawdown is the largest peak-to-trough decline in the Engine's sampled
USDT equity curve (starting balance plus realized and unrealized P&L), with
percentage drawdown measured against the running peak. It happens to equal the
ending net loss here; it is not computed from the minimum free USDT balance.

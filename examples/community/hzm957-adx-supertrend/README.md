# ADX-gated Supertrend flip

Long-only trend following on 1-minute bars. A plain Supertrend flip fires
constantly in sideways markets; this document only takes the flip when ADX
says a trend actually exists and directional movement agrees, which is the
whole idea: fewer, better entries instead of every flip.

## Rules

- **Market / timeframe:** SIM BTCUSDT spot, 1-minute bars (the document is
  venue-agnostic; retarget the instrument ref to trade it elsewhere).
- **Entry (all three on the same bar close):**
  1. Close crosses above the Supertrend line (ATR period 10, multiplier 3).
  2. ADX(14) is above 20, so the market is trending, not ranging.
  3. +DI is above -DI, so directional movement agrees with the flip.
- **Sizing:** risk 0.5% of balance per trade, measured against the distance
  from entry to the Supertrend line (wired into the order's stop input),
  with a hard ceiling of 25% of balance per position.
- **Exit (`risk.exit`):** stop 2 ATR below entry, target 2.5R, stop trailed
  to breakeven after 1R, and a 240-bar time stop so a dead trade cannot sit
  forever.
- **Risk rules:** one position at a time (`onlyWhenFlat`), long only, no
  averaging down, no leverage.

Parameters (`stPeriod`, `stMult`, `adxMin`, `riskPct`) are exposed for sweeps;
the reported run uses the defaults above.

## Data

Generated sample data, exactly reproducible: the example project's seeded
random walk (seed 7, start price 50,000 USDT, drift term
`(rand - 0.48) * price * 0.002`), 20,000 one-minute bars from
2025-01-01T00:01Z. This is synthetic data for checking the document runs and
behaves; it is not evidence the strategy makes money on a real market.

Engine commit: `a0e400c3438e` (main, cloned 2026-12-18).
Instrument fees come from the sample instrument: maker 0.1%, taker 0.1%.

## Reproduce

From the repository root:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/hzm957-adx-supertrend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/hzm957-adx-supertrend/backtest.json --output ./reports
```

Starting balance 100,000 USDT, cash account, simulated venue. The engine
writes `reports/hzm957-adx-supertrend/result.json`; the copy submitted here
is that file from the run below.

## Result (checkable figures, USDT)

From `result.json` / console summary of the run above:

- Iterations: 20,000 bars, 2025-01-01T00:01Z → 2025-01-14T21:20Z
- Orders: 175 · Fills: 153 · Positions: 56 (all closed, all long)
- Win rate: 44.6% (25 winners / 31 losers)
- Final account value: **100,197.45 USDT** (start 100,000.00)
- PnL: **+197.45 USDT (+0.20%)**, fees paid 2,800.61 USDT
- Maximum drawdown: 887.44 USDT (0.89%)
- Profit factor: 1.06 · Sharpe: 0.84 · Expectancy: +3.53 USDT/position
- Average duration: 1h15m41s

Honest read: on this synthetic series the ADX gate keeps the strategy roughly
breakeven-to-slightly-positive after very heavy fees (2,800 USDT of fees on
197 USDT of PnL). The entry filter works as designed; whether it survives real
market data and lower-fee venues is exactly what a reviewer should test next.

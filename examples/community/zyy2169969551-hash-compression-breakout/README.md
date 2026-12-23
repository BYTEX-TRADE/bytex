# Compression breakout (long only)

> **Status: built and backtested.** Engine commit `a0e400c`, .NET SDK
> 10.0.405. `result.json` in this directory is the Engine output from the
> submitted `backtest.json`; a re-run reproduced every figure exactly
> (only run timestamps/elapsed differ).

## Trading idea

Trade the exit from a quiet range, in the direction of the prevailing trend,
and refuse every other setup. Most breakouts fail; the filters exist to skip
the ones that fail for known reasons:

1. **Compression.** The prior 20 bars (current bar excluded, via
   `DonchianChannel(period, excludeCurrent: true)`) span at most 1.5% of their
   midpoint: `(upper - lower) / middle <= 0.015`. A wide prior range is not a
   coil, it is already a move.
2. **Breakout.** The close is above that prior range's upper band.
3. **Trend.** The close is above the 50-period EMA, so the breakout is with
   the trend, not against it.
4. **Momentum, not exhaustion.** RSI(14) is between 50 and 75 inclusive.
5. **Not violent.** ATR(14) is at most 2% of the close. A huge ATR at entry
   means the "breakout" bar is a spike and the stop would be enormous.

This is not a parameter change of the shipped EMA-cross or breakout-retest
examples: entry requires the conjunction of compression, breakout, trend and
RSI conditions, and exits are ATR-defined rather than a cross back.

## Market and input

- Spot, long only, one instrument. Reference configuration: `SIM/BTCUSDT`,
  1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`), the same
  series shape as `examples/configs/backtest-ema-cross.json`.
- Bar-close decisions only; market orders. No tick, quote or book input.
- The timeframe is a configuration choice, not part of the idea: on 1-minute
  bars the 48-bar time stop is 48 minutes and fees matter a great deal; on
  1-hour bars the same parameters describe a multi-day swing. Any reported
  result must state which timeframe produced it.

## Entry and exit

Entry (all must hold on the same bar close, while flat and out of cooldown):
the five conditions above. Quantity is the fixed `tradeSize` (default
0.1 base units).

Exit (first to trigger, checked on each subsequent bar close):

| Exit | Condition |
| --- | --- |
| Stop | close <= entry close - 1.5 x ATR at entry |
| Target | close >= entry close + 3.0 x ATR at entry (2R at the defaults) |
| Invalidation | close < EMA(50) |
| Time stop | 48 bars held without any of the above |

After any exit, 12 bars of cooldown with no new entry.

The entry reference is the signal bar's close, not the fill price, and exits
are close-based, not resting stop orders. Both choices are deliberate
simplicity, and both cost realism: slippage moves the true stop distance, and
an intra-bar crash through the stop is only acted on at that bar's close.
A production version should place a resting stop and anchor risk to the fill.

## Position sizing and risk

Fixed quantity (`tradeSize`), no leverage, at most one position, long only.
Fixed quantity is **not** fixed risk: risk per trade is approximately
`tradeSize x 1.5 x ATR`, which varies with volatility. Before any live use,
size from a risk budget instead, e.g.
`tradeSize = riskBudget / (1.5 x ATR)` capped by a maximum share of balance,
and use the engine's pre-trade limits / loss limit as the outer guard.
Never run this (or any community strategy) live on the strength of a
backtest alone.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `rangePeriod` | 20 | Prior bars in the Donchian range |
| `trendPeriod` | 50 | EMA trend filter |
| `rsiPeriod` | 14 | RSI period |
| `atrPeriod` | 14 | ATR period |
| `maxCompressionRatio` | 0.015 | Max prior-range width / midpoint |
| `minRsi` / `maxRsi` | 50 / 75 | RSI entry band |
| `maxAtrRatio` | 0.02 | Max ATR / close at entry |
| `stopAtrMultiple` | 1.5 | Stop distance in entry ATRs |
| `targetAtrMultiple` | 3.0 | Target distance in entry ATRs |
| `maxBarsHeld` | 48 | Time stop, in bars |
| `cooldownBars` | 12 | No-entry bars after an exit |
| `tradeSize` | 0.1 | Fixed quantity, base units |

Warm-up is governed by the slowest input (EMA 50, plus the 20-bar excluded
range), so the first ~70 bars can produce no entry. A backtest window must be
long enough that warm-up is a small fraction of it, and the window, dataset
and seed/checksum must be recorded here once the run exists.

## Backtest result (reproducible)

Data: the repository's seeded synthetic sample catalog, 20,000 one-minute
bars of `SIM/BTCUSDT`, written with the examples program. Synthetic
random-walk data proves the strategy runs deterministically and shows its
fee/turnover behaviour; it says nothing about profitability, and the
result below is negative, as expected on noise with taker fees.

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet build examples/community/zyy2169969551-hash-compression-breakout
mkdir -p plugins/compression-breakout
cp examples/community/zyy2169969551-hash-compression-breakout/bin/Debug/net10.0/CompressionBreakout.dll plugins/compression-breakout/
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest \
  --config examples/community/zyy2169969551-hash-compression-breakout/backtest.json \
  --output ./reports
```

Result (`reports/compression-breakout-sample/result.json`, copied here as
`result.json`; period 2025-01-01T00:01Z to 2025-01-14T21:20Z, starting
balances 1,000,000 USDT + 10 BTC, `barExecution: ohlcPath`):

- Orders 530, positions 265 (all closed, all long), win rate 34.0%
  (90 winners / 175 losers), average duration 21m34s.
- USDT ending balance 997,950.20, PnL -2,049.80 (-0.20%),
  commissions 3,666.75 USDT, max drawdown 2,070.57 USDT (0.21%),
  profit factor 0.45, expectancy -7.74 USDT.
- Commissions exceed the gross loss: on 1-minute synthetic bars the
  strategy trades far too often (265 round trips in 20,000 bars) and
  donates its edge to fees. That is the honest headline of this run;
  a longer timeframe and archived real bars are the next step, not
  parameter tuning on this dataset.

## Risks and known limitations

- **False breakouts in chop** are the expected main loss source; compression
  plus cooldown reduce, not remove, them. Fees on a 1-minute timeframe can
  exceed the gross edge — check commissions against gross P&L in the result.
- **Close-based exits** gap through stops in fast markets; reported drawdown
  understates intra-bar risk.
- **Fixed quantity** means risk per trade floats with ATR (see sizing above).
- **Parameter sensitivity:** 1.5% compression and the 50-75 RSI band are
  round, un-optimised choices. If a parameter sweep is run, report the whole
  grid, not the best cell; a strategy that only works at one cell is curve-fit.
- **Regime dependence:** a long-only trend breakout should be expected to
  bleed in a sustained downtrend or a flat, mean-reverting market. A result
  from one window is one regime.
- Order rejection is not handled: if the entry order is rejected, the
  strategy believes a position is open until an exit condition fires. This
  must be fixed (track fills/rejections) before any sandbox or live use.
- Not investment advice. Backtest, sandbox, then decide.

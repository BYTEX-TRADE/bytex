# RSI + VWAP band mean reversion (range regime)

A long-only dip buyer that refuses to catch a falling knife in a trend. It
enters only when three independent conditions agree that the market is
ranging and stretched:

1. **RSI(14) < 35** — momentum is oversold.
2. **Close below the lower VWAP band** (`level.vwapBands`, k = 1.5) — price
   is stretched under where volume actually traded.
3. **ADX(14) < 25** — no strong trend, so mean reversion is the right
   regime assumption rather than trend continuation.

Any one condition alone fires constantly on one-minute bars; the
conjunction is the strategy. Position size is fixed at 0.25 BTC, one
position at a time (`onlyWhenFlat`), and every entry is protected by a
resting exit: stop 1.5 ATR(14) under entry, target 2R. A dip that keeps
falling is cut at the stop instead of averaged.

Market: `bx-market:v2/SIM/BTCUSDT`, one-minute last-price bars.

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK
10.0.405, Ubuntu 24.04.5 LTS x86_64. Data is the repository's own seeded
sample catalog (random walk, seed 7, start price 50,000, 5,000 bars) —
no external data, nothing to download:

```sh
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -c Release -- documents validate \
  --document examples/community/bray-chain-rsi-vwap-reversion/strategy.json
dotnet run --project src/Bytex.Cli -c Release -- backtest \
  --config examples/community/bray-chain-rsi-vwap-reversion/backtest.json \
  --output ./reports
```

Starting balances 1,000,000 USDT + 10 BTC, cash account, simulated venue
fees and fills as configured by the engine defaults. The document
validates clean: `valid (0 warnings)`.

## Result (this run, `result.json`)

Period 2025-01-01T00:01Z to 2025-01-04T11:20Z, 5,000 iterations:

- Orders 42, positions 14 (closed 14, open 0), win rate 21.4%
  (3 winners / 11 losers), average duration 23m09s
- USDT 1,000,000.00 -> 999,502.01, PnL -497.99 (-0.05%), fees 365.31
- Max drawdown 576.96 (0.06%), profit factor 0.18

Honest read: on this seeded random walk the strategy loses slowly, and
fees are 73% of the loss. What the regime filter does buy is restraint —
14 positions and a 0.06% drawdown against the shipped EMA-cross example's
86 positions and 0.31% drawdown on the same data. It is a ranging-market
template with a hard stop, not a claim of edge on synthetic data.

**AI assistance:** this entry was written and run by an AI agent working
on this account at the owner's instruction; every figure above is from
the run recorded in `result.json`.

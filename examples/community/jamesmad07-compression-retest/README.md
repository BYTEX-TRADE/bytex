# Compression Breakout, Retest Hold

Author: Kamala Sans (`jamesmad07`). AI assistance was used to draft and test
this entry; every figure below was produced by running the Engine locally and
is reported as-is, including the loss.

Long-only BTCUSDT, 4-hour bars. The idea is to refuse the breakout bar itself:
most Donchian breakouts that are chased immediately fail, so this document
only enters when the market comes back, touches the breakout level, and holds
it.

## Rules

1. **Compression first.** Bollinger bandwidth (20, 2) must have compressed:
   the z-score of bandwidth over 50 bars below -0.5 latches a compression
   state for up to 50 bars.
2. **Expansion.** While compression is latched, a close crossing above the
   prior 20-bar Donchian high (`excludeCurrent`) with ADX(14) above 20 arms
   the setup for 6 bars.
3. **Retest hold entry.** On a later bar (never the breakout bar) whose low
   touches the breakout level within 0.2% while the close stays above it,
   buy at market. No retest, no trade.
4. **Risk.** One position at a time, sized to risk 0.75% of balance against a
   stop 1.2 ATR(14) below the breakout level. Target 2.5R, stop trailed to
   breakeven after 1.5R, 90-bar (15-day) time stop, 12-bar cooldown after a
   losing close, entries halted after a 2% realised daily loss.

Parameters (`donchian`, `adxMin`, `riskPct`) are conventional values chosen
before the backtest, not grid-searched.

## Backtest

- Data: Binance public BTCUSDT 4h klines, 2023-01-01 to 2026-12-31 UTC,
  8,766 bars, fetched from `data-api.binance.vision` `/api/v3/klines`.
  CSV columns `timestamp,open,high,low,close,volume` (unix_ms), SHA-256
  `091b2fbde488b6026c49a05d77e5b29c47e9e4aaf60e9154f61cf1e4ea42c19a`.
  The CSV itself is not committed; refetching the same range reproduces it.
- Engine commit `3019939`, SIM venue, starting balance 100,000 USDT,
  maker/taker fee 0.1% each, `ohlcPath` bar execution, no seed (real data).
- Result (`result.json`): 19 closed positions, 4 winners / 15 losers
  (21.1% win rate), ending balance 90,594.81 USDT, PnL -9,405.19 USDT
  (-9.41%), fees 2,948.73 USDT, max drawdown 18,002.24 USDT (16.58%),
  profit factor 0.65. **This configuration lost money over the full period.**
  The retest filter cuts trade count hard (19 trades in 4 years) and the few
  large winners do not cover the many small stop-outs plus fees.

### Neighbourhood check (same data and fees, parameter overrides only)

| Donchian | ADX min | Trades | PnL % |
|---|---|---|---|
| 15 | 18 | 26 | -12.22 |
| 15 | 20 | 23 | -5.84 |
| 15 | 25 | 16 | -4.25 |
| 20 | 18 | 22 | -15.55 |
| **20** | **20** | **19** | **-9.41** |
| 20 | 25 | 13 | -9.49 |
| 30 | 18 | 17 | -2.71 |
| 30 | 20 | 15 | +2.16 |
| 30 | 25 | 11 | -2.15 |

Eight of nine neighbours lose; the single positive cell is not evidence of an
edge and the submitted defaults were not moved to it.

## Reproduce

From the repository root, after importing the CSV described above into
`./catalog` as `bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider` for instrument
`bx-market:v2/SIM/BTCUSDT` (price increment 0.01, size increment 0.00001,
maker/taker fee 0.001):

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/jamesmad07-compression-retest/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/jamesmad07-compression-retest/backtest.json \
  --output ./reports
```

Validation reports `valid (0 warnings)`. The backtest reproduces the figures
above (57 orders, 19 closed positions, ending 90,594.81 USDT).

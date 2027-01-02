# Quiet pin-bar VWAP reclaim

Long-only mean-reversion document strategy (Engine strategy document v2) by
[@faisalnugroho](https://github.com/faisalnugroho).

## Idea

Fade a dip only when the market is quiet enough that fading is not fighting a
trend, and only after sellers visibly reject the low:

1. **Bullish pin bar** (`cond.pattern.pinBar`, wick ratio 0.5, body max 0.4) —
   a lower-wick rejection bar.
2. **Close below the daily VWAP** (`ind.vwap` + `ind.distance` percent < 0) —
   price is stretched under the session's volume-weighted mean, so the trade
   is a reclaim toward VWAP, not a chase.
3. **CMO slope turning up** (`ind.cmo` period 14, `ind.slope` lookback 3 > 0) —
   Chande momentum has stopped falling.
4. **Quiet regime** (`ind.adx` period 14 < 30) — no strong trend to fade.

All four must hold on the same bar (`cond.all`). One position at a time
(entry/manage phases, `onlyWhenFlat`).

## Risk rules

- Market buy, sized at **10% of balance** (`percentOfBalance`).
- Stop **1.5 × ATR(14)** below entry, target **2R**, stop trails to breakeven
  after **1R**, **240-bar time stop** (`risk.exit`).
- Parameters exposed for sweeps: `cmoPeriod`, `adxCap`, `atrMult`, `sizePct`.

## Market and data

- Instrument `bx-market:v2/SIM/BTCUSDT`, 1-minute bars
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- Backtest data is the repository's own seeded synthetic catalog, so a
  reviewer can reproduce it exactly with no download or account:
  `write-sample-catalog ./catalog 20000` writes 20,000 one-minute random-walk
  bars (seed 7, start price 50,000, from 2025-01-01T00:01Z).
- Starting balances 1,000,000 USDT + 10 BTC, SIM cash venue, engine default
  fee/fill simulation (book depth, partial fills).

## Reproduce

From the repository root, with the .NET 10 SDK installed:

```sh
dotnet build -m:1
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/faisalnugroho-quiet-pinbar-vwap-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/faisalnugroho-quiet-pinbar-vwap-reclaim/backtest.json \
  --output ./reports
```

Recorded on engine commit `3019939dab7045b6fc9102ba1a93f1e6407f760e`
(2026-12-31), .NET SDK 10.0.405, Ubuntu 24.04 x86_64. Validation:
`valid (0 warnings)`. A rerun reproduced the figures below exactly.

## Result (synthetic data, stated plainly)

`result.json` is the Engine's own output for the configuration above.
Period 2025-01-01T00:01Z → 2025-01-14T21:20Z, 20,000 bars:

| Figure | Value |
|---|---|
| Orders | 294 |
| Positions | 98 closed, 0 open |
| Win rate | 28.6% (28 winners, 70 losers) |
| USDT start → end | 1,000,000.00 → 983,132.96161156 |
| PnL | −16,867.03838844 USDT (−1.69%), all realized |
| Fees | 19,430.65051522 USDT |
| Max drawdown | 17,340.27226074 USDT (1.73%) |
| Profit factor | 0.29 |

This is a **negative result on synthetic random-walk data**, and the fees
alone exceed the loss: on 1-minute bars with no real edge in the data, 98
round trips at this size pay more in commissions than the reclaim earns.
The entry filter does what it says (98 quiet-regime pin-bar entries under
VWAP in 20,000 bars, average hold about 22 minutes); whether it has an edge
on real venue data is untested and not claimed here.

## AI use

AI-assisted: an AI agent (Muse) helped design the document, run the
validation and backtest, and draft this README. All figures are the
Engine's own output from the commands above.

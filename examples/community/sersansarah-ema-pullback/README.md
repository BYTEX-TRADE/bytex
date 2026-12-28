# EMA pullback reclaim (trend-filtered)

A long-only pullback strategy as a version 2 strategy document. It does not
chase breakouts: it waits for price to dip to the fast EMA inside an
established uptrend and buys the reclaim, so the entry sits near structure
instead of at the extreme.

## Idea and rules

- **Trend filter:** close above EMA 200, and EMA 21 above EMA 50. No longs
  against the trend or with broken structure.
- **Entry:** the close crosses back above EMA 21 (bar-close confirmation)
  while RSI(14) is above 50 (momentum agrees) and below 70 (not already
  overextended).
- **Stop:** 0.5 × ATR(14) below EMA 50 — under the structure the trade idea
  depends on, with volatility room.
- **Target:** 2R. **Trail:** stop moves to breakeven after 1R.
- **Sizing:** risk 1% of the balance on the stop (`riskPercent`), capped at
  10% of the free balance (`maxPercentOfBalance`) so a tight stop cannot
  stake the account. One position at a time (`onlyWhenFlat`).
- **Cooldown:** no new entry for 60 bars after a losing trade.

All periods are in bars, so the same document retargets by changing the
candle series: it was designed for hourly bars (EMA 200 = trend, EMA 50 =
structure, EMA 21 = pullback zone, mirroring a common H4/H1/M15 workflow
collapsed onto one timeframe). The submitted backtest runs it on the
engine's synthetic 1-minute sample instead — see below — which is a
mechanics and risk check, not evidence of an edge.

## Market and data

- Instrument: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- Data: the engine's own synthetic sample catalog, generated deterministically
  (seed 7, start price 50,000, from 2025-01-01T00:01:00Z). No subscription,
  no download, nothing to redistribute:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

- Starting balances: 1,000,000 USDT and 10 BTC on the SIM cash venue.
  Fees and fills are the simulated venue's defaults (taker commission and
  partial fills appear in `result.json`).

## Reproduce

From the repository root, at engine commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8` with the .NET 10 SDK:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/sersansarah-ema-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sersansarah-ema-pullback/backtest.json --output ./reports
```

Validation reported: `valid (0 warnings)`. Rerunning the backtest reproduced
the submitted figures exactly (orders, positions, ending balance).

## Reported result (check these in `result.json`)

| Figure | Value |
|---|---|
| Period | 2025-01-01T00:01:00Z → 2025-01-14T21:20:00Z (20,000 bars) |
| Orders / positions | 561 / 187 (all closed) |
| Win rate | 29.4% (55 winners, 132 losers) |
| Ending balance | 974,856.90 USDT (start 1,000,000) |
| PnL | −25,143.10 USDT (−2.51%) |
| Commissions | 36,964.09 USDT |
| Max drawdown | 25,335.20 USDT (2.53%) |
| Profit factor | 0.39 |

The result is negative, and that is expected here: a random-walk series has
no trend to pull back within, 1-minute bars maximise fee drag (commissions
exceed the gross loss), and the EMA-200 warm-up eats the first 200 bars.
What the run does prove is the part a reviewer can check: the document
validates clean, entries only fire with trend + structure + RSI aligned,
every position is protected by the ATR-offset stop and 2R target, sizing
never exceeded the 10% ceiling, and the figures reproduce exactly. On real
hourly data the same document is the intended configuration; no claim is
made that it would be profitable there.

## Parameters

`emaFast` 21, `emaMid` 50, `emaTrend` 200, `rsiFloor` 50, `rsiCap` 70,
`atrMult` 0.5, `riskPct` 1 — all declared in `strategy.json` with ranges,
so a sweep can vary them without editing nodes.

# EMA trend RSI pullback reclaim

Long-only pullback strategy as a version 2 strategy document (`strategy.json`).

## Idea

Most EMA-cross entries buy strength after the move. This entry waits for a
dip inside an established uptrend and buys the reclaim:

- **Trend filter:** fast EMA (30) above slow EMA (120) on 1-minute bars.
- **Not overbought:** RSI(14) below 55 at entry.
- **Trigger:** close crosses back above the fast EMA (pullback reclaim),
  confirmed on bar close.
- **Exit / risk:** ATR(14) stop at 1.5x ATR from entry, 2R target, trail to
  breakeven after 1R. Fixed size 0.25 BTC, only when flat, one position at
  a time (entry/manage phases).

Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute last-price bars.

## Reproduce

Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Data is the
engine's own generated sample catalog (5,000 bars,
2025-01-01T00:01Z to 2025-01-04T11:20Z), so no download or subscription
is needed:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/kiooai11-ema-rsi-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/kiooai11-ema-rsi-pullback/backtest.json --output ./reports
```

Starting balances: 1,000,000 USDT + 10 BTC on the SIM cash venue. Fees and
fills are the simulator defaults (taker commission visible per fill).

## Result (this run, `result.json`)

| Figure | Value |
| --- | --- |
| Orders / positions | 249 / 83 (83 closed, 0 open) |
| Win rate | 28.9% (24 winners, 59 losers) |
| USDT start -> end | 1,000,000.00 -> 997,800.61 |
| PnL | -2,199.39 USDT (-0.22%) |
| Fees | 2,230.51 USDT |
| Max drawdown | 2,199.39 USDT (0.22%) |
| Profit factor | 0.27 |

Honest read: on the generated sample the strategy loses roughly its fees —
the gross edge is near zero at 1-minute frequency with taker costs, and the
trend+RSI filters mainly cut trade count versus a plain EMA cross (249
orders here vs 178 orders / -2,966 USDT for the built-in EMA-cross example
at 0.5 BTC on the same data). The document is submitted as a reproducible
baseline for parameter work (slower bars, maker entries, wider targets),
not as a profitable system. AI tools were used to author this entry; the
backtest above was run locally with the commands shown.

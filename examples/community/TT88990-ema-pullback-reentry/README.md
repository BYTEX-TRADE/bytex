# EMA pullback re-entry (trend-filtered RSI recovery)

A long-only pullback strategy. It does **not** buy the EMA cross itself (that is
the shipped `ema-cross` example). It only trades inside an established uptrend,
waits for a pullback to drag RSI down, and buys the recovery.

## Idea

Trend crosses tend to buy after the move has already happened, and in a range
they whipsaw. This document instead separates *where* trading is allowed (the
trend filter) from *when* to enter (the RSI recovery after a dip), so entries
sit lower, closer to the stop under the trend line, and the same risk budget
buys a better reward-to-risk. The trade-off is honest: a strong trend that
never pulls back is missed entirely.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (spot, long only)
- Bars: 1-minute, last price, provider source
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- The slow EMA (240 bars ≈ 4 hours of 1-minute bars) is the trend line; the
  fast EMA is 60 bars.

## Entry (all must hold on a bar close)

1. Close above the slow EMA (`cond.compare` gt) — price is in an uptrend.
2. Fast EMA above the slow EMA — the trend is aligned, not just a spike.
3. RSI(14) crosses back above 40 (`cond.cross` against a pinned level) — a
   pullback happened and momentum is recovering.

Only one position at a time (`onlyWhenFlat`).

## Exit and risk

- `risk.exit` places the stop at the slow EMA minus 1.5×ATR(14), a target at
  2R, and trails the stop to breakeven after 1R.
- Sizing is `riskPercent` 0.5% of balance per trade, capped by
  `maxPercentOfBalance` 5% so a near stop can never balloon the position.
- The buy node's stop input is wired to the slow EMA, which is what the
  risk-percent sizing measures against.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `fast` | 60 | Fast EMA period (bars) |
| `slow` | 240 | Slow EMA / trend period (bars) |
| `rsiPeriod` | 14 | RSI period |
| `rsiRecovery` | 40 | RSI level whose upward cross triggers entry |
| `atrMult` | 1.5 | Stop offset below the slow EMA, in ATR multiples |
| `riskPct` | 0.5 | Percent of balance risked per trade |

## Data and reproduction

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2` (2026-12-12).
.NET SDK 10.0.405, Ubuntu 24.04.5 LTS.

The backtest uses the repository's own synthetic catalog (seeded random walk,
seed 7, start price 50,000), generated with:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

That writes 20,000 one-minute SIM BTCUSDT bars starting 2025-01-01T00:01Z.
This is generated data, not real market history — the figures below show the
document runs and behaves as described; they are not evidence of an edge on
real markets. Starting balances: 1,000,000 USDT and 10 BTC, cash account,
maker/taker fee 0.1% (the SIM instrument defaults).

Validate and run, from the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/TT88990-ema-pullback-reentry/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/TT88990-ema-pullback-reentry/backtest.json --output ./reports
```

Validation result: `valid (0 warnings)`.

## Reported result (`result.json`)

Backtest `tt88990-ema-pullback-reentry`, 2025-01-01T00:01Z →
2025-01-14T21:20Z, 20,000 iterations. Rerunning the commands above reproduced
these figures exactly.

- Orders: 126; positions: 42 (41 closed, 1 open at the end)
- Win rate: 73.2% (30 winners, 11 losers)
- USDT: start 1,000,000.00, end 965,679.25 (the difference is BTC bought and
  held); PnL **+16,680.36 USDT (+1.67%)**, realized +16,507.10, unrealized
  +173.27, fees 4,208.98 USDT
- Max drawdown: 1,171.78 USDT (0.12%); profit factor 7.19; expectancy
  +403.85 USDT per closed position
- BTC: start 10.00, end 10.54

AI assistance was used to write and test this document, as the hackathon rules
allow; every figure above comes from actually running the commands shown.

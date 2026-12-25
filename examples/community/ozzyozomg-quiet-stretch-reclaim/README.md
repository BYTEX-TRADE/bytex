# Quiet-market stretch reclaim

A long-only mean-reversion strategy document (Engine document format v2) that
only trades when the market is quiet. It is built around a two-phase setup:
price must first stretch below the lower Bollinger band, and only a later
reclaim of that band — while ADX says there is no strong trend — opens a
position. The idea is to buy a washed-out dip in a ranging market and to stay
out of the same dip when it is part of a trending sell-off, which is where
plain band-touch mean reversion usually gets hurt.

This entry was prepared with AI assistance and was validated and backtested
end to end before submission. Every figure below comes from the actual run
whose `result.json` is included here.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated venue, spot, cash account)
- Input: 1-minute last-price bars,
  `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- Evaluation: at each bar close (the document default)

## Rules

**Setup (phase `watch` → `armed`).** A bar closes below the lower Bollinger
band (period 50, width 2.5 standard deviations). That arms the setup; nothing
is bought yet.

**Entry (in phase `armed`, all four must hold on the same bar).**

1. The close crosses back above the lower Bollinger band (the reclaim).
2. ADX(14) is below 22 — the quiet-market gate.
3. The post-loss cooldown is not active (no entry for 120 bars after a losing
   position closes).
4. The day's realised loss is under 2% of the free balance (UTC day).

Entry is a market buy, only while flat. If price instead recovers to the
Bollinger middle band without an entry, the setup expires and the strategy
returns to `watch`. After an entry fills it also returns to `watch`, so a new
stretch is required for the next trade.

**Exit (`risk.exit`, attached to the entry position).**

- Target: the Bollinger middle band as it stood when the position opened
  (`target.unit = level`, fed by `bb:middle`). If the middle band is already
  at or below the fill price, the engine places no target and the stop and
  time stop govern the exit.
- Stop: 2.5 × ATR(14) below the entry price.
- Time stop: 480 bars (8 hours on 1-minute bars).
- No trailing stop: the thesis is a return to the mean, so the target is the
  exit, not the start of a trend ride.

**Position sizing and risk.** `riskPercent` sizing risks 0.5% of the balance
against the ATR stop distance (the stop level is computed in the graph as
close − 2.5 × ATR and fed to the order node's `stop` input), with an
estimated-value ceiling of 10% of the free balance
(`maxPercentOfBalance`), so a very quiet ATR cannot inflate the position.
One position at a time (`onlyWhenFlat`). The cooldown and daily loss limit
above bound how often and how much it can lose in a day.

All of the numbers above are document parameters (`bbPeriod`, `bbK`,
`adxMax`, `stopAtr`, `riskPct`, `timeStopBars`, `cooldownBars`,
`dailyLossPct`) and can be swept or overridden from the backtest
configuration.

## Reproduce the run

Engine: BYTEX 1.0.1, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`.
Data: the repository's own synthetic sample catalog — a seeded random walk
(seed 7 in `examples/Bytex.Examples/TestData.cs`, start price 50,000 USDT,
from 2025-01-01T00:00:00Z), 20,000 one-minute bars. No account, no network
data, nothing to download beyond the .NET 10 SDK. The sample instrument
charges 0.1% maker and 0.1% taker fees.

From the repository root:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ozzyozomg-quiet-stretch-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ozzyozomg-quiet-stretch-reclaim/backtest.json --output ./reports
```

`backtest.json` starts the SIM cash account with 100,000 USDT, uses
`ohlcPath` bar execution, and has no parameter overrides, so the document's
own parameter values are what ran. The engine writes
`reports/ozzyozomg-quiet-stretch-reclaim/result.json`; the copy in this directory is
that file from the run reported below. Rerunning the same commands reproduced
identical `fills.csv` and `positions.csv` (deterministic replay).

## Result (synthetic data — read the caveat)

Period 2025-01-01T00:01:00Z → 2025-01-14T21:20:00Z, 20,000 bars. All amounts
in USDT.

| Figure | Value |
| --- | ---: |
| Orders | 72 |
| Fills | 49 |
| Positions (closed / open) | 24 (24 / 0) |
| Exits by target / by stop | 17 / 7 |
| Winners / losers (win rate) | 7 / 17 (29.2%) |
| Average position duration | 22m 15s |
| Starting balance | 100,000.00 |
| Ending balance | 99,590.90847733 |
| Realised P&L | −409.09152267 (−0.41%) |
| Commissions paid | 479.27969790 |
| Maximum drawdown | 418.87140255 (0.42%) |

Caveat, stated plainly: this is a loss, and on this data it could hardly be
otherwise. The sample series is a random walk — by construction it has no
mean reversion to harvest — so the run proves the document validates, trades,
sizes, stops, targets and cools down as designed, not that the idea has an
edge. Gross of commissions the 24 trades made about +70 USDT; the 0.1%
per-side fees on 1-minute bars are what push it negative. Anyone evaluating
the idea itself should run it on real ranging-market data at a timeframe
where the band width is large compared with fees, and should treat the ADX
gate and the reclaim trigger — not these figures — as the contribution.

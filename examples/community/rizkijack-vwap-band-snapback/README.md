# VWAP band snapback with RSI exhaustion

A long-only mean-reversion entry that buys a stretched move under the daily
VWAP's lower band only when two independent exhaustion reads agree, and takes
profit at the VWAP itself instead of hoping for a close above it.

## The idea

The daily VWAP is the volume-weighted fair price of the session; a band k
standard deviations around it marks where price has moved away from fair value
rather than where it is trending. A close under the lower band says the market
is stretched to the downside.

Stretched alone is not enough: a falling knife is also "stretched". Two more
reads have to agree on the same bar:

- RSI(3) at or below 8 - short-term selling is exhausted.
- Z-score of price over 20 bars at or below -1.75 - the move is extreme
  relative to its own recent distribution, not just below a wide band.

When all three hold, the strategy buys 0.5 BTC market.

**Exit** is left to `risk.exit`, which places two resting orders and a time
stop when the position opens:

- Target: a resting order at the VWAP level. A mean-reversion trade wants the
  touch of fair value, not a bar close above it, so the target is a level
  order rather than a condition.
- Stop: 6 ATR(14) below the fill - deliberately wide, because a tight stop on
  a fade is just a donation to noise.
- Time stop: 180 bars. If price neither reverts nor stops out, the trade is
  wrong about being quick and is closed anyway.

`onlyWhenFlat` keeps it from pyramiding into a deeper move, and the whole
document repeats (`repeat.enabled: true`), so it keeps taking the next
opportunity after each position closes.

## Market and data

- Instrument: `bx-market:v2/SIM/BTCUSDT` (the engine's simulated BTC/USDT spot
  instrument, price precision 2, size precision 6).
- Candle series: 1-minute bars, `last` price, from the provider.
- Data: the engine's deterministic synthetic random walk from
  `examples/Bytex.Examples -- write-sample-catalog`, default seed, 5,000 bars
  starting at 50,000 USDT from 2025-01-01T00:00:00Z. Regenerate it with the
  command below - no subscription or download is involved, so a reviewer gets
  byte-identical input.

## Reproduce the run

From the repository root, on commit `a0e400c` (`Hackathon (#2)`) with .NET SDK
10.0.405:

```bash
# 1. the synthetic catalog this run reads
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 5000

# 2. validate the document
dotnet run --project src/Bytex.Cli -c Release -- documents validate \
  --document examples/community/rizkijack-vwap-band-snapback/strategy.json

# 3. the backtest
dotnet run --project src/Bytex.Cli -c Release -- backtest \
  --config examples/community/rizkijack-vwap-band-snapback/backtest.json
```

The run writes `result.json` and a tearsheet into
`reports/vwap-band-snapback/vwap-band-snapback/`.

## Figures a reviewer can check

`result.json` in this directory is that run's output, unedited. Currency is
USDT.

| Figure | Value |
| --- | --- |
| Bars processed | 5,000 (2025-01-01T00:01Z -> 2025-01-04T11:20Z) |
| Orders | 27 |
| Positions | 8, all closed (6 winners, 2 losers) |
| Win rate | 75.0% |
| Average hold | 1h 32m 30s |
| Starting balance | 1,000,000.00 USDT |
| Ending balance | 1,000,215.47 USDT |
| Total P&L | +215.47 USDT (+0.02%) |
| Commissions | 413.08 USDT |
| Max drawdown | 318.56 USDT (0.03%) |
| Sharpe / Sortino | 13.28 / 0 |
| Profit factor | 2.34 |
| Expectancy | 26.93 USDT per trade |
| Largest winner / loser | +222.68 / -144.67 USDT |

Rerunning the same configuration reproduces the ending balance, commissions,
drawdown and profit factor exactly (the timestamps and elapsed time in
`result.json` differ by construction).

## What the run does not show

The input is a synthetic random walk, so the figures say the graph wires up and
trades the way it is meant to - they say nothing about an edge on a real market.
Eight round trips is also a small sample, and the parameters were chosen by
looking at this one walk, so treat the profit factor as an upper bound, not an
estimate. The Sharpe ratio is meaningless at this sample size. Run the same
document against an archived catalog with more bars before drawing any
conclusion, and expect the fees to matter: 27 orders cost 413 USDT against a
215 USDT net edge.

# Supertrend flip in an uptrend

A trend-following entry on a fifteen-minute chart: take the Supertrend flip up, but only
while price is above a long moving average, and leave on the flip back down. It is the
opposite family to the band-reversion entry in `renggo897-band-reversion`: this one pays
for a move that keeps going, that one pays for a move that comes back.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (the generated SIM series, so anyone can rerun it).
- Bars: 15 minutes, computed from the one-minute provider series in the catalog.
- Long only, one position at a time, one instrument.

## Rules

| | |
| --- | --- |
| Entry | close crosses **above** the Supertrend line (10 periods, multiplier 3) **and** close is above the 200-period EMA, judged on the bar close |
| Exit | close crosses **below** the Supertrend line |
| Size | fixed 0.1 BTC per entry |
| Risk | `act.order` is `onlyWhenFlat`, so no adding to a losing position; `risk.cooldown` blocks a new entry for 4 bars after any close, which keeps a whipsaw at the flip from re-entering on the next bar |

The EMA filter is the risk rule that matters: without it the strategy takes every flip,
including the ones against the larger trend. There is no stop loss beyond the Supertrend
line itself, which is a volatility-scaled trailing level - when the trend turns, that line
is where the position leaves.

## Reproduce it

Engine commit `0cc833d` (2026-12-22), .NET SDK 10.0.405.

```sh
# 1. the dataset: 20,000 generated one-minute bars for SIM/BTCUSDT
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. the document passes the same validator CI uses
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/renggo897-supertrend-flip/strategy.json

# 3. the run
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/renggo897-supertrend-flip/backtest.json --output ./reports
```

The dataset is generated, not archived: the generator takes no seed and the same command
produces the same bars. `catalog/` and `reports/` are not part of this entry.

## The result

`result.json` is the engine's own output from that run. Figures to check:

| | |
| --- | --- |
| Period | 2025-01-01T00:01Z to 2025-01-14T21:20Z, 20,000 one-minute bars |
| Orders / positions | 13 orders, 7 positions (6 closed, 1 open at the end) |
| Win rate | 66.7 % (4 winners, 2 losers), average hold 1 day 12 h |
| USDT total PnL | **+3,018.41 (+3.02 %)**, of which 2,851.65 realised and 166.75 unrealised |
| USDT cash at the end | 93,552.33 - the other 9,466.07 is the 0.1 BTC still held, which is why the cash balance is below the starting 100,000 while the PnL is positive |
| Commissions | 92.92 USDT |
| Max drawdown | 241.36 (0.24 %), Sharpe 14.81, profit factor 24.35 |
| BTC account | 10.00 -> 10.10 (the open position) |

Seven positions is a small sample: this is a trend follower on fourteen days of generated
data, so the figures say the rules behave, not that the edge is proven.

## Parameters

| Name | Default | Range | What it does |
| --- | --- | --- | --- |
| `stPeriod` | 10 | 2-100 | Supertrend ATR period |
| `stMultiplier` | 3 | 0.5-10 | Supertrend ATR multiple |
| `emaPeriod` | 200 | 20-500 | trend filter |
| `cooldownBars` | 4 | 0-100 | bars blocked after any close |

# Bollinger band reversion

A mean-reversion entry on a five-minute chart: buy when the close drops out of the
lower Bollinger band, sell when it comes back through the middle. It is the other side
of the breakout idea - instead of betting that a move continues, it bets that a stretch
away from the average is paid back.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (the generated SIM series, so anyone can rerun it).
- Bars: 5 minutes, computed from the one-minute provider series in the catalog.
- Long only, one position at a time, one instrument.

## Rules

| | |
| --- | --- |
| Entry | close crosses **below** the lower Bollinger band (20 periods, 2 standard deviations), judged on the bar close |
| Exit | close crosses **above** the middle band (the 20-period mean), judged on the bar close |
| Size | fixed 0.1 BTC per entry |
| Risk | `act.order` is `onlyWhenFlat`, so no averaging down and no second position; `risk.cooldown` blocks a new entry for 6 bars after any close, so a falling market is not bought bar after bar |

There is no stop loss on purpose: the exit is the mean reversion itself. That is the
weakness of the idea and the README says so rather than hiding it - a band reversion
strategy that keeps buying into a trend is exactly how this family of strategies dies,
and the cooldown only slows that down.

## Reproduce it

Engine commit `0cc833d` (2026-12-22), .NET SDK 10.0.405.

```sh
# 1. the dataset: 20,000 generated one-minute bars for SIM/BTCUSDT
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. the document passes the same validator CI uses
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/renggo897-band-reversion/strategy.json

# 3. the run
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/renggo897-band-reversion/backtest.json --output ./reports
```

The dataset is generated, not archived: the generator takes no seed and the same
command produces the same bars. `catalog/` and `reports/` are not part of this entry;
regenerate them with the commands above.

## The result

`result.json` is the engine's own output from that run. Figures to check:

| | |
| --- | --- |
| Period | 2025-01-01T00:01Z to 2025-01-14T21:20Z, 20,000 one-minute bars |
| Orders / positions | 104 orders, 52 positions, all closed |
| Win rate | 32.7 % (17 winners, 35 losers), average hold 57 minutes |
| USDT account | 100,000.00 -> 99,520.91, **-479.09 (-0.48 %)**, max drawdown 500.96 (0.50 %) |
| Commissions | 724.02 USDT |
| BTC account | untouched (10.00) |

**The strategy loses money on this series, and the README says so.** The loss is small
and entirely explained: 52 round trips pay 724 USDT in fees, and the generated series is
close to a random walk, so the reversion edge the entry assumes is not there to collect.
What the run does show is that the rules behave as written - one position at a time, a
cooldown after every close, no runaway drawdown.

## Parameters

| Name | Default | Range | What it does |
| --- | --- | --- | --- |
| `period` | 20 | 5-200 | Bollinger lookback |
| `k` | 2 | 0.5-5 | band width in standard deviations |
| `cooldownBars` | 6 | 0-200 | bars blocked after any close |

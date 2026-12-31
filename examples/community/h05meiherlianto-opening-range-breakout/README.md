# Opening range breakout

A long-only breakout that only trades the first hours of the UTC day. The
opening hour prints a range; if price closes above that range while the
morning window is still open, the strategy follows, and it is flat again by
midday either way. Outside the window it does nothing, however good the
breakout looks.

## Idea

- The opening range is the highest high and lowest low of the last 60
  completed one-minute bars (`level.range`, current bar excluded), which
  during the entry window is dominated by the day's first hour.
- Entry, all on the same bar close:
  - the close crosses above the range high (`cond.cross`, bar-close
    confirmation, so an intrabar spike that falls back does not trigger);
  - the range is not already exhausted: its width is below six ATR(14),
    so the move being chased has not already travelled several times the
    typical bar range;
  - the bar time is inside the entry window, 01:00-06:00 UTC;
  - the post-close cooldown (120 bars) has expired;
  - the daily loss limit (1% of balance, UTC day) has not been hit.
- Exit by whichever comes first: 1.5 ATR stop, 2R target, breakeven trail
  after 1R, 300-bar time stop, or the end of the morning window at
  12:00 UTC. Nothing is held into the afternoon.

The time gate is the strategy. A generic range breakout trades all day and
pays fees on every false break; this one spends its risk only where the
session-open range is the reference level other participants are watching,
and it refuses ranges that are already wide relative to volatility.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget the single instrument
  reference in `strategy.json` for another spot pair).
- Input: one-minute last-price bars, evaluated on bar close.
- Direction: long only, one position at a time (`onlyWhenFlat`).

## Risk rules

- Risk-percent sizing at 0.1% of balance measured against the range low,
  capped at 2% of balance in notional so a tight range cannot inflate the
  position (and its fees).
- Protective exit (`risk.exit`): stop 1.5 ATR(14) from entry, target 2R,
  breakeven trail after 1R, time stop after 300 bars.
- Hard flat by 12:00 UTC via the morning-window close.
- Cooldown of 120 bars after any close; daily loss limit 1% of balance.

## Backtest configuration

`backtest.json` runs the document on the Engine's seeded synthetic catalog:
20,000 one-minute SIM BTCUSDT bars from the examples project (random walk,
seed 7, start price 50,000), starting balances 1,000,000 USDT and 10 BTC,
maker/taker fees 0.1%. The data is synthetic and driftless, and it has no
session structure at all, which is exactly what an opening-range strategy
needs in real data. This backtest therefore measures behaviour and cost
control only; no edge is claimed.

Engine commit used: `0cc833dadc17d5e616a2109f1c7f184541184ab8`.
.NET SDK 10.0.405.

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog-rqt 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/h05meiherlianto-opening-range-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/h05meiherlianto-opening-range-breakout/backtest.json --output ./reports-orb
```

The validator reports `valid (0 warnings)`. The submitted `result.json` is
the Engine result from that configuration; rerunning reproduces the
figures below.

## Result (submitted run)

Period 2025-01-01T00:01Z to 2025-01-14T21:20Z, 20,000 bars, USDT account:

| Figure | Value |
| --- | --- |
| Orders | 54 |
| Positions closed | 18 (5 winners, 13 losers, win rate 27.8%) |
| Average position duration | 17m 23s |
| Starting balance | 1,000,000.00 USDT |
| Ending balance | 999,323.35 USDT |
| Realised PnL | -676.65 USDT (-0.07%) |
| Fees paid | 719.99 USDT |
| Maximum drawdown | 877.29 USDT (0.09%) |
| Profit factor | 0.26 |
| Expectancy | -37.59 USDT per position |

Fees exceed the total loss, as expected on driftless data. An earlier,
stricter parameter set (range cap three ATR, 360-bar cooldown) traded once
in the same 14 days and made 54.82 USDT; one trade proves nothing, so the
submitted parameters are the ones that actually exercise the rules, and
both runs are recorded here for auditability.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `rangeBars` | 60 | Opening range length in bars |
| `maxRangeAtr` | 6 | Widest tradable range, in ATR(14) |
| `atrStop` | 1.5 | Stop distance in ATR(14) |
| `riskPct` | 0.1 | Risk per trade, percent of balance |

Entry window (01:00-06:00 UTC), flat-by time (12:00 UTC), cooldown and the
daily loss limit are fixed in the document rather than parameters, because
they define the strategy rather than tune it.

# Three strikes governor

A long-only strategy document (Engine version 2 JSON). Most community
strategies are an entry signal with a stop attached. This one is built the
other way round: the entry is deliberately plain, and the interesting part is
the governor that decides when the strategy is allowed to trade at all, and
when it must stop itself.

## Idea

1. **Trend quality, not just trend direction.** A 240-bar linear regression
   must slope up *and* fit well (R-squared above 0.30). A rising market that
   the regression cannot explain is chop wearing a trend costume, and the
   strategy stands aside.
2. **Location.** Close above the daily VWAP, so entries happen on the side of
   the day's average price where buyers have been paying up.
3. **Trigger.** Money Flow Index (14) crosses above its 50 midline while still
   below 70: volume-weighted momentum resuming, not yet exhausted. The
   midline is a `level.pinned` constant series at 50.
4. **Session.** Entries only on weekdays between 13:30 and 20:00 UTC, the
   liquid US session. Exits are never session-gated.
5. **The governor.** Four risk nodes wired as one gate in front of the order:
   - `risk.dailyLoss` at 0.75% of balance. With 0.25% risk per trade that is
     exactly three full-risk strikes, then no more entries that UTC day.
   - `risk.cooldown` 240 bars after any losing close, so a stop-out cannot
     immediately re-enter the same move.
   - `risk.maxPositions` 1, plus `onlyWhenFlat` on the order.
   - Position size capped at 12% of the free quote balance, so a tight stop
     can never stake more than that share of the account.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget the one `marketKey` to run
  it elsewhere).
- Input: 1-minute bars, last price, evaluated on bar close.
- Long only, one position at a time.

## Entry and exit

- **Entry**: market buy when trend quality, location, trigger, session and
  governor all hold on the same bar close.
- **Stop**: 180-bar range low minus 0.5 x ATR(14) (`risk.exit`, level anchor).
- **Target**: 2R.
- **Trail**: stop moves to breakeven after +1R.
- **Time stop**: 720 bars (12 hours of 1-minute bars), so a position opened
  in the US session is never carried into the next day's session by default.

## Position sizing and risk

`riskPercent` sizing at 0.25% of balance per trade, capped at 12% of the free
quote balance (`maxPercentOfBalance`). The daily loss limit of 0.75% is three
times the per-trade risk by construction: three strikes and the strategy is
done for the day, whatever the signal says.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `regressionPeriod` | 240 | Regression lookback in bars |
| `rSquaredMin` | 0.30 | Minimum regression fit quality |
| `mfiPeriod` | 14 | Money Flow Index period |
| `mfiCap` | 70 | MFI must be below this at entry |
| `rangeLookback` | 180 | Bars for the stop range low |
| `riskPct` | 0.25 | Percent of balance risked per trade |

Fixed in the document, not parameters: session 13:30-20:00 UTC weekdays,
daily loss limit 0.75% of balance, cooldown 240 bars after a losing close,
max 1 position, target 2R, breakeven after 1R, time stop 720 bars.

## Reproduce the run

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/badidoyoclipper-three-strikes-governor/strategy.json

dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/badidoyoclipper-three-strikes-governor/backtest.json \
  --output ./reports
```

Data: the deterministic sample catalog (generated, seed 7, start price
50,000 USDT, from 2025-01-01T00:00:00Z), 20,000 one-minute bars, fees from
the sample instrument (maker/taker 0.001), starting balances 1,000,000 USDT
and 10 BTC, cash account on the SIM venue. The Engine writes
`reports/three-strikes-governor/result.json`; the copy in this directory is
that file, unmodified. All money figures are USDT.

## Engine result

Run on Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` with
.NET SDK 10.0.405. `documents validate` reported
`Three strikes governor: valid (0 warnings)`. Figures below are copied from
the included `result.json` (USDT unless stated):

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z, 20,000 bars |
| Orders / fills | 37 / 83 |
| Positions | 11 total, 10 closed, 1 open at the end |
| Closed record | 8 winners, 2 losers, 80.0% win rate |
| Starting USDT balance | 1,000,000.00 |
| Ending USDT balance | 894,858.20018848 (the rest of the account sits in BTC, ending BTC balance 11.311958 from 10) |
| Realized P&L | +16,878.97223777 |
| Unrealized P&L | +2,170.12996005 |
| Total P&L | +19,049.10219782 (+1.90%) |
| Commissions | 2,522.92699151 |
| Maximum drawdown | 2,968.44910156 (0.29%) |
| Profit factor / expectancy | 11.31 / 1,700.10 |

The sample catalog drifts upward, which flatters a long-only trend strategy.
These figures prove the document runs and the governor engages on the
deterministic sample, nothing about live markets.

## Independent check (not the Engine result)

The same rules were re-implemented in Python and run over a locally generated
20,000-bar random walk with the same shape as the sample catalog (seed 7,
start 50,000, 0.1% taker fee both sides, 1,000,000 USDT start, stop checked
before target inside a bar) as a sanity check that the logic trades and that
the governor engages: 13 trades, 12 wins, net +32,613.76 USDT, maximum
drawdown 1,239.18 USDT, exits 8 target / 1 stop / 4 time, and the cooldown
gate blocked 6 further signals after the one losing close. The sample
generator has a slight upward drift, which flatters any long-only trend
strategy; these numbers say nothing about live markets and are not a
substitute for the Engine's own `result.json`.

## AI disclosure

This strategy document and README were drafted with AI assistance, checked
against the shipped example documents (`breakout-retest`, `support-bounce`,
`ema-cross`) and the node catalog documentation. The submitter ran the Engine
validation and the backtest above; the included `result.json` is the Engine's
own output from that run.

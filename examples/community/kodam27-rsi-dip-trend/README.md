# RSI dip in an uptrend — kodam27

Community strategy entry for the Bytex Open-Source Trading Engine Hackathon
(Community strategy track). A strategy document (JSON, schema 2.0) — no C#
needed. Long-only, one position at a time.

## Trading idea

Short-term washouts inside a longer uptrend tend to snap back; washouts in a
downtrend tend to keep falling. So the entry needs both:

- **Dip:** RSI(14) below 35 on 1-minute bars.
- **Trend filter:** close above EMA(100).
- **Cooldown:** no entry for 30 bars after a losing close (`risk.cooldown`),
  so a failing dip is not bought again and again.

Exit, whichever comes first:

- RSI(14) recovers above 55 (`act.close`), or
- ATR(14) stop at 2×ATR under entry / target at 1.5R (`risk.exit`), with the
  stop trailed to breakeven after 1R.

Sizing is fixed 0.25 BTC, capped at 25% of the free balance
(`maxPercentOfBalance`), and entries only happen while flat
(`onlyWhenFlat`). All thresholds are document parameters
(`rsiPeriod`, `dipLevel`, `exitLevel`, `trendPeriod`, `size`,
`cooldownBars`), so a sweep can vary them without editing the graph.

This is not a parameter tweak of a shipped example: none of `ema-cross`,
`breakout-retest` or `support-bounce` combines an RSI washout entry, a slow
EMA trend filter, an RSI-recovery exit and a loss cooldown.

## Market and data

- Instrument: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- Data: the repository's own seeded synthetic sample catalog — 5,000
  one-minute bars from `TestData.RandomWalkBars` (seed 7, start price
  50,000), written by the shipped example program. Generated data, no
  subscription, nothing to redistribute: anyone with this repository
  regenerates the identical catalog.
- Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
- Account: cash, starting balances 1,000,000 USDT + 10 BTC; simulated venue
  fees as defined by the sample instrument (0.1% taker in the fills).

## Reproduce

From the repository root (needs the .NET 10 SDK):

```sh
# 1. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kodam27-rsi-dip-trend/strategy.json

# 2. Generate the sample catalog (5,000 seeded bars)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 3. Validate against the catalog, then run the backtest
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kodam27-rsi-dip-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/kodam27-rsi-dip-trend/backtest.json --output ./reports
```

`backtest.json` points `payload.documentPath` at this directory's
`strategy.json` and reads bars from `./catalog`; paths are relative to the
repository root.

## Reported figures (check these)

From `result.json` in this directory (engine JSON result of the run above;
currency USDT unless stated):

- Iterations: 5,000 bars, 2025-01-01T00:01Z → 2025-01-04T11:20Z
- Orders: 22; positions: 6 (6 closed, 0 open); winners 1, losers 5
  (win rate 16.7%)
- Ending balance: **999,862.54574250 USDT** (start 1,000,000)
- Realized PnL: **-137.45425750 USDT**; commissions 158.09175750 USDT
- Max drawdown: 173.71839750 USDT (0.0174%)
- BTC balance unchanged at 10 BTC

Honest read: on this seeded random walk the strategy **loses a little**, and
fees (158.09 USDT) are larger than the loss — the dip entries do not recover
fast enough to pay 0.1% taker fees at 0.25 BTC on 1-minute bars. The entry is
submitted as a runnable, checkable document, not as a profitable system;
longer bars, a lower dip threshold or cheaper execution are the obvious
next experiments, all reachable through the document parameters. Rerunning
the backtest reproduces every figure above exactly (only the run timestamps
and elapsed seconds differ).

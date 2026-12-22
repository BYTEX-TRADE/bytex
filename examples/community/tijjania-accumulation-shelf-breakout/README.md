# Accumulation shelf breakout

Long-only BTC-USDT strategy on 1-hour bars, written as a Bytex strategy
document (`strategy.json`, no C#). The idea is to separate a break out of a
quiet accumulation shelf from a break that is just one thin print: price must
have spent two days in a tight range while volume was quietly accumulating,
and momentum must be warm but not already stretched.

## Rules

Entry, evaluated on the bar close, only when flat:

- The previous 48 completed bars form a shelf: `(range high - range low) /
  range low <= 5%`.
- The close crosses above that 48-bar range high.
- On-balance volume is higher than 24 bars ago (OBV slope over 24 bars > 0),
  so the shelf was accumulated, not distributed.
- RSI(14) is between 52 and 72.
- At least 24 bars have passed since the last losing close (cooldown).

Position and risk:

- Allocation 20% of the free USDT balance per trade, hard-capped at 25% of
  the balance by the sizing ceiling.
- Stop 2 ATR(14) below the entry; target 2.5R.
- Once the trade is 1R in profit the stop trails to breakeven.
- A 72-bar (3-day) time stop closes a trade that goes nowhere.
- One position at a time; no shorting, no leverage, spot cash account.

## Backtest

Engine commit `a0e400c`, .NET SDK 10.0.405, Ubuntu 24.04.5 LTS.

Data: OKX public `BTC-USDT` 1-hour history candles, confirmed bars only,
4,499 bars from 2026-06-10 19:00 UTC to 2026-12-15 05:00 UTC. The CSV used
(`timestamp,open,high,low,close,volume`, Unix milliseconds) has SHA-256
`eeaeb2da233d267a97acebff31e1d8663e45a92b7d82c3f44ac6e9d6038dc3a2`.
It was fetched from the public endpoint
`https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=1H&limit=300`,
paging backwards with `after=<oldest timestamp>` and keeping only rows whose
confirm flag is `1`. No data file is redistributed in this submission; a
reviewer who fetches the same window should get the same checksum, allowing
for OKX revising a candle after the fact.

Starting balance 100,000 USDT, no BTC. Fees and fills are the simulated
venue defaults for the OKX instrument definition (maker/taker rates from the
catalog instrument, bar-driven fills bounded by the size on offer); nothing
in `backtest.json` overrides them. No parameter overrides and no seed: the
document defaults are the traded parameters, and rerunning the backtest
reproduces every figure below (only the run timestamps and elapsed time in
`result.json` differ).

Reproduce, from the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/tijjania-accumulation-shelf-breakout/strategy.json

dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file ./btc-usdt-okx-1h.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/tijjania-accumulation-shelf-breakout/backtest.json \
  --output ./reports
```

`documents validate` reports `valid (0 warnings)`, with and without
`--catalog ./catalog`.

## Result

From `result.json` (the engine's own JSON output for the run above):

| Figure | Value |
| --- | ---: |
| Period | 2026-06-10 19:00 UTC to 2026-12-15 05:00 UTC (4,499 hourly bars) |
| Orders / fills | 68 / 44 |
| Positions | 22 closed, 0 open (7 winners, 15 losers, 31.8% win rate) |
| Final account value | 100,115.32 USDT (from 100,000 USDT, +0.12%) |
| Realized PnL | +115.32 USDT |
| Fees paid | 849.26 USDT |
| Maximum drawdown | 1,808.29 USDT (1.81%) |
| Profit factor | 1.04 |
| Average trade duration | about 19.3 hours |

This is a near-breakeven result over one six-month window, and the fees
(849.26 USDT) are most of the story: the gross edge barely covers trading
costs at a 20% allocation. It is not a claim that the strategy is profitable
live. The parameters are round, defensible defaults (48-bar shelf, 5% width,
RSI 52-72, 2 ATR stop, 2.5R target), not a fitted optimum, and a different
window will give a different answer.

# Inside-bar trend breakout

A long-only price-action strategy document (Engine strategy document format
version 2). It waits for volatility to compress into an **inside bar** — a bar
whose high and low both sit inside the previous ("mother") bar's range — and
only trades the breakout when the broader trend agrees.

## Rules

- **Market / timeframe:** BTC/USDT spot, 1-minute candles (`last` price). The
  document is retargetable: change the instrument's `marketKey` and the candle
  series definition.
- **Setup:** the previous bar is an inside bar
  (`prevHigh < motherHigh` and `prevLow > motherLow`, via two
  `level.prevBar` nodes with `back` 1 and 2).
- **Entry:** market buy when the current close breaks **above the mother
  bar's high** and is also above the trend EMA (`trendPeriod`, default 50).
  One position at a time (`onlyWhenFlat`).
- **Exit / risk:** stop under the mother bar's low minus `bufferAtr`
  (default 0.25) × ATR(14); target at 2R; the stop trails to breakeven after
  +1R. Position size risks `riskPct` (default 0.25%) of the account balance
  against that stop distance, so a wide mother bar automatically trades
  smaller.

Parameters (`trendPeriod`, `bufferAtr`, `riskPct`) are declared in
`strategy.json` with ranges, so a sweep can vary them without editing nodes.

## Reproduce the backtest

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2` (main at submission
time). Data is the repository's own seeded sample catalog — synthetic
random-walk minute bars, seed 7, starting at 50,000 — so no data files are
redistributed and anyone can regenerate the exact input:

```sh
# from the repository root
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/cuan41-inside-bar-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/cuan41-inside-bar-breakout/backtest.json --output ./reports
```

`backtest.json` starts the SIM cash account with 1,000,000 USDT and 10 BTC,
uses the sample instrument's fees (0.1% maker/taker) and bar-based fills, and
points at the submitted `strategy.json`. The run writes
`reports/cuan41-inside-bar-breakout/result.json`; the copy submitted here as
`result.json` is that file.

## Reported figures (checkable in `result.json`)

Period 2025-01-01T00:01Z → 2025-01-04T11:20Z, 5,000 bars:

| Figure | Value |
| --- | --- |
| Orders / positions | 54 / 17 (16 closed, 1 open) |
| Win rate (closed) | 87.5% (14 winners, 2 losers) |
| USDT PnL | +35,878.61 (+3.59%), realized +36,925.97 |
| Commissions paid | 33,378.78 USDT |
| Max drawdown | 24,642.93 USDT (2.46%) |

**Read these numbers with care.** The seeded random walk drifts strongly
upward over this window (roughly 50,000 → 57,500), so a long-only
trend-filtered strategy is flattered by the data, and commissions nearly
equal the gross profit — on 1-minute bars the inside-bar stop is tight, the
risk-based size is correspondingly large, and fees are the dominant cost.
The submission demonstrates the document mechanics (inside-bar detection,
trend gate, ATR-buffered structural stop, risk-percent sizing) on fully
reproducible data; it is not evidence of an edge on real markets. A longer
timeframe or a minimum stop distance would be the first things to test
before taking it further.

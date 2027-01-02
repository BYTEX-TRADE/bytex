# Squeeze breakout

A long-only breakout strategy for a market that has just gone quiet.

It buys the first close above the 20-bar high, but only when Bollinger band
width sits at least one standard deviation below its own 120-bar norm and the
50-bar EMA is above the 200-bar EMA. The idea is that a compressed range which
breaks in the direction of the larger trend tends to continue, while a breakout
out of an already-expanded range is the one that fails.

## Market, data and timeframe

- Instrument: BTC/USDT spot on the simulated venue `SIM`
  (`bx-market:v2/SIM/BTCUSDT`), 1-minute bars, price type `last`.
- Data: generated locally by the repository's own example generator, so no
  venue account, subscription or redistributed dataset is needed. 50,000 bars
  starting 2025-01-01T00:01:00Z at a start price of 50,000, seed 7:

  ```sh
  dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 50000
  ```

  The generator is a random walk with a small positive drift
  (`drift = (rand − 0.48) × price × 0.002` per bar), so the sample is a rising
  market. That is why a long-only result is positive here; it is not evidence
  of a live edge.
- Engine: BYTEX 1.0.3, repository commit `3019939`.

## Rules

Entry is judged at bar close and needs all three conditions:

1. **Squeeze.** Bollinger band width (20 bars, 2σ) is at least 1 standard
   deviation below its own 120-bar z-score (`ind.zscore` over `ind.bbands.width`).
2. **Breakout.** The close crosses above the previous 20-bar high
   (`ind.donchian`, `excludeCurrent: true`, so the current bar can break it).
3. **Trend.** The 50-bar EMA is above the 200-bar EMA.

Exit is a `risk.exit` node:

- Stop: the 20-bar low minus 1 × ATR(14), placed when the position opens.
- Target: 3R, where R is the entry-to-stop distance.
- Trail: after 2R in profit the stop trails 2 × ATR(14) behind the close, and
  never loosens.

Sizing and guards:

- `riskPercent` 0.5: each trade risks 0.5% of the free balance at its stop,
  capped at 25% of the free balance in notional (`maxPercentOfBalance`).
- `risk.cooldown`: 30 bars after any close before a new entry is considered.
- `risk.dailyLoss`: no new entry once the day has realised a 3% loss of the
  free balance. It did not bind in this run.

| Parameter | Default | Meaning |
| --- | --- | --- |
| `lookback` | 20 | Breakout range, bars |
| `squeezeWindow` | 120 | Baseline for the band-width z-score, bars |
| `squeezeZ` | −1 | Band width must be at or below this z-score |
| `trendFast` / `trendSlow` | 50 / 200 | Trend filter EMAs |
| `stopAtr` | 1 | Stop offset under the range low, ATR multiples |
| `targetR` | 3 | Profit target, R multiples |
| `trailAfterR` / `trailAtr` | 2 / 2 | Trail start and distance |
| `riskPct` | 0.5 | Risk per trade, % of free balance |
| `cooldownBars` | 30 | Cooldown after a close |
| `dailyLossPct` | 3 | Daily loss limit, % of free balance |

## Reproduce the run

From the repository root:

```sh
# 1. synthetic catalog (deterministic, seed 7)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 50000

# 2. validate the document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/dannytungadi5-squeeze-breakout/strategy.json \
  --catalog ./catalog

# 3. run the backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/dannytungadi5-squeeze-breakout/backtest.json \
  --output ./reports
```

The run is deterministic: two consecutive runs produced identical `result.json`
apart from the elapsed-time field. The report lands in
`reports/squeeze-breakout/`; `result.json` in this directory is that file.

## Results

From `reports/squeeze-breakout/result.json`, currency USDT, position size in BTC:

| Figure | Value |
| --- | ---: |
| Bars / iterations | 50,000 / 73,000 |
| Period | 2025-01-01T00:01Z → 2025-02-04T17:20Z |
| Orders | 171 |
| Positions | 57 (56 closed, 1 open at the last bar) |
| Fills | 536 |
| Win rate | 78.6% (44 winners, 12 losers) |
| Equity | 1,000,000 → 1,096,230.38 USDT (+9.62%) |
| Realised P&L | 97,013.61 USDT |
| Unrealised at the last bar | −783.23 USDT |
| Commissions | 29,661.42 USDT |
| Max drawdown | 4,731.03 USDT (0.47%) |
| Sharpe / Sortino | 18.76 / 125.12 |
| Profit factor / expectancy | 5.70 / 1,737.28 USDT per trade |
| Average position duration | 02:48:45 |

Two things to read carefully. The summary's `[USDT] end` is the cash balance
(822,740.29), not the account value: the last position was still open at the
final bar, and the +9.62% is the equity curve, which includes the 0.969 BTC
held at that moment. Commissions are the largest single cost in the run, because
risk sizing off a 1-ATR stop makes positions large; the 25% notional ceiling is
what keeps them bounded.

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | The version 2 strategy document |
| `backtest.json` | The run configuration: venue, balances, catalog, document |
| `result.json` | The engine's JSON result of that run (about 9 MB: every order, fill, position and both equity curves) |

## Known limits

- Synthetic data with an upward drift. This is a reproducible rule test, not a
  track record.
- Long only, one position at a time, one instrument, no funding or margin.
- The squeeze filter is restrictive: 57 positions over 50,000 minutes, so the
  win rate has a wide error bar.

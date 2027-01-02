# Donchian turtle trend

A long-only trend follower in the turtle tradition: buy strength, then let the
trail decide when the trend is over.

It buys the first close above the 55-bar high while the 50-bar EMA is above the
200-bar EMA. There is no fixed target. The trade ends when the 2 ATR stop under
the range low is hit, or when the trailing stop two ATR behind the close is
taken out after the trade has earned 1R. The idea is that a market in an
established uptrend spends more time continuing than reversing, so the cost of
the losers is paid by a few long winners.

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
  (`drift = (rand − 0.48) × price × 0.002` per bar), so the sample rises. A
  long-only trend follower is expected to do well on it; this is a rule test,
  not evidence of a live edge.
- Engine: BYTEX 1.0.3, repository commit `3019939`.

## Rules

Entry is judged at bar close and needs both conditions:

1. **Breakout.** The close crosses above the previous 55-bar high
   (`ind.donchian`, `excludeCurrent: true`, so the current bar can break it).
2. **Trend.** The 50-bar EMA is above the 200-bar EMA.

Exit is a `risk.exit` node:

- Stop: the 55-bar low minus 2 × ATR(14), placed when the position opens.
- Trail: after 1R in profit the stop trails 2 × ATR(14) behind the close, and
  never loosens.
- No fixed profit target. `targetR` is left at the schema maximum (8R) so that
  in practice the trail and the stop close every trade; the run closed 130 of
  131 positions this way.

Sizing and guards:

- `riskPct` 0.5: each trade risks 0.5% of the free balance at its stop, capped
  at 25% of the free balance in notional (`maxPercentOfBalance`).
- `risk.cooldown`: 30 bars after any close before a new entry is considered.
- `risk.dailyLoss`: no new entry once the day has realised a 3% loss of the
  free balance. It did not bind in this run.

| Parameter | Default | Meaning |
| --- | --- | --- |
| `lookback` | 55 | Breakout range, bars |
| `trendFast` / `trendSlow` | 50 / 200 | Trend filter EMAs |
| `stopAtr` | 2 | Stop offset under the range low, ATR multiples |
| `targetR` | 8 | Nominal target, R multiples (effectively off) |
| `trailAfterR` / `trailAtr` | 1 / 2 | Trail start and distance |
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
  --document examples/community/dannytungadi5-donchian-turtle/strategy.json \
  --catalog ./catalog

# 3. run the backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/dannytungadi5-donchian-turtle/backtest.json \
  --output ./reports
```

The run is deterministic: the document validates with 0 warnings and the
backtest finished in about 7 seconds over 73,000 iterations. The report lands
in `reports/donchian-turtle/`.

## Results

From `reports/donchian-turtle/result.json`, currency USDT, position size in BTC:

| Figure | Value |
| --- | ---: |
| Bars / iterations | 50,000 / 73,000 |
| Period | 2025-01-01T00:01Z → 2025-02-04T17:20Z |
| Orders | 393 |
| Positions | 131 (130 closed, 1 open at the last bar) |
| Win rate | 87.7% (114 winners, 16 losers) |
| Equity | 1,000,000 → 1,286,178.03 USDT (+28.62%) |
| Realised P&L | 285,589.52 USDT |
| Unrealised at the last bar | +588.51 USDT |
| Commissions | 74,219.21 USDT |
| Max drawdown | 11,129.29 USDT (0.87%) |
| Sharpe / Sortino | 25.13 / 131.41 |
| Profit factor / expectancy | 6.70 / 2,199.32 USDT per trade |
| Average position duration | 04:18:31 |

Read the last two rows of the balance carefully. The summary's
`[USDT] end` is the cash balance (963,974.98), not the account value: the last
position was still open at the final bar, so part of the balance sits in the
0.1416 BTC bought at the end. The +28.62% is the equity curve, which includes
that position. Commissions are the largest single cost in the run (74,219 USDT
against 285,590 USDT realised), because a 2 ATR stop lets positions get large
before the 25% notional ceiling binds.

## Known limits

- Synthetic data with an upward drift, so the result says the rules behave as
  intended on a trending series; it says nothing about live performance.
- Long only, one position at a time, one instrument, no funding or margin.
- The trail is what produces most of the result: the stop is wide (2 ATR under
  the 55-bar low), so losing trades are few but large, and the win rate is high
  for the same reason.
- The 87.7% win rate comes from 130 closed trades on one synthetic month. The
  error bar is wide.

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | The version 2 strategy document |
| `backtest.json` | The run configuration: venue, balances, catalog, document |
| `result.json` | The engine's JSON result of that run (not in this PR: about 12 MB, every order, fill, position and both equity curves). Regenerate it with the commands above |

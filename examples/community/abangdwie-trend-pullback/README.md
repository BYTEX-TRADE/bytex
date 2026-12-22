# Trend pullback RSI reset (abangdwie)

Long-only BTC strategy document (Engine v2 format, `strategy.json`), 1-hour bars.

## Idea
Most pullback entries buy weakness inside a downtrend. This one refuses to:
it only buys when three independent conditions agree that a pullback has
cooled inside an intact uptrend.

## Rules
- **Trend filter:** close above EMA(50).
- **Momentum reset:** RSI(14) strictly between 40 and 60 — neither oversold
  capitulation nor overbought chase.
- **Trigger:** an up bar (close > open) while both conditions hold.
- **Sizing:** 25% of balance per entry, one position at a time (`onlyWhenFlat`).
- **Exit (`risk.exit`):** stop −0.8% from entry, target +1.6% (2R), or a
  60-bar time stop, whichever comes first. No trailing.

Phases: `scan` → (buy filled) → `manage` → (protect closed) → `scan`, repeating.

## Engine result (submitted `result.json`)
Run 2026-12-22 on BYTEX commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`
with the .NET 10.0.405 SDK. `documents validate` (with `--catalog`) passed:
valid, no findings. The backtest was run twice; the second run reproduced
every figure exactly (only run timestamps/elapsed differ in `result.json`).

Data: Coinbase public BTC-USD 1h candles, 2026-09-01T00:00Z →
2026-12-22T00:00Z, 2,688 bars (one missing hour in the source series),
imported as SIM BTCUSDT bars — the prices are BTC-USD, the SIM instrument
is only the Engine container. Included here as `btc-usd-1h.csv`
(SHA-256 `04a9017f75e7a31790cede94a397433f8acc564aa87bb5b48a9ac68f351cdd27`;
source JSON SHA-256
`d3eb2258647e86eee32d5b8f3a1a20e25dd5f18d0af77f14af69a1ff4194da1a`).
Instrument `btcusdt-sim.json`: price tick 0.01, size step 0.000001,
maker/taker fee 0.10% each. Starting balance 10,000 USDT, SIM cash venue,
Engine default fill model, no parameter overrides, no seed.

| Figure (USDT unless noted) | Value |
| --- | ---: |
| Starting balance | 10,000.00 |
| Final balance | 9,465.68 |
| Net P&L | −534.32 (−5.34%) |
| Orders / fills | 241 / 160 |
| Positions (closed / open) | 80 / 0 |
| Winners / losers / win rate | 24 / 56 / 30.0% |
| Total commissions | 387.02 |
| Max drawdown | 707.57 (7.06%) |
| Sharpe / Sortino / profit factor | −3.41 / −4.25 / 0.60 |
| Buy-and-hold same window | −42.8% |

Honest read: the window was a severe downtrend, so a long-only strategy
lost money; the trend filter's value was capital preservation
(−5.34% vs −42.8% buy-and-hold), not profit. Parameters are conventional
(EMA 50, RSI 40–60, 2R) and were not cherry-picked from a grid search.

## Reproduce
From the repository root, with the .NET 10 SDK:

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog-trend-pullback \
  --file examples/community/abangdwie-trend-pullback/btcusdt-sim.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-trend-pullback \
  --file examples/community/abangdwie-trend-pullback/btc-usd-1h.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_s
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/abangdwie-trend-pullback/strategy.json \
  --catalog ./catalog-trend-pullback
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/abangdwie-trend-pullback/backtest.json \
  --output ./reports
# Engine writes reports/trend-pullback-rsi-reset/result.json
```

## Independent mirror cross-check
The same logic was also mirrored in plain Python over the same candles
(signal and fill at bar close, stop checked before target intrabar,
0.10% fee per side, 25% sizing): final 9,465.26 USD (−5.35%), 85 trades,
30.6% win rate, max drawdown 674.80 USD. Full output:
`python-mirror-result.json`. The close agreement with the Engine result
(9,465.68 USDT, 80 positions) cross-checks the document wiring; the small
difference is the Engine's fill/fee timing.

# Turtle regime breakout (daily BTC/USDT)

A long-only daily trend strategy in the Engine's version 2 strategy-document
format (`strategy.json`, no C#). It is a deliberate, slower cousin of the
classic Turtle breakout: it trades rarely, sizes by risk instead of by
conviction, and lets winners run behind a trailing stop instead of taking a
fixed target.

## Idea

Most daily BTC breakouts fail because they fire inside a sideways regime or
on a volume-less spike. This document requires three independent witnesses
before it risks anything:

1. **Breakout** — the daily close crosses above the prior 55-day Donchian
   high (`ind.donchian`, current bar excluded, judged at the bar close).
2. **Regime** — EMA(50) is above EMA(200), so the breakout agrees with the
   prevailing trend instead of fighting it.
3. **Volume** — the 20-day slope of on-balance volume is positive, so the
   move is being accumulated, not just marked up.

## Entry, exit, sizing, risk

- **Entry:** market buy at the close that satisfies all three conditions,
  only while flat.
- **Sizing:** `riskPercent` 0.5 — a stop-out costs about 0.5% of the
  balance. The stop distance used for sizing is computed in the graph
  itself (`close − 2.5 × ATR(14)`, via two `ind.math` nodes) so it matches
  the protective stop exactly. Position value is additionally capped at
  25% of the free balance (`maxPercentOfBalance`), because a tight ATR
  would otherwise buy a very large position.
- **Stop:** 2.5 × ATR(14) below the fill (`risk.exit`, entry anchor).
- **Target:** none. After the trade is 1R in profit the stop trails
  3 × ATR behind the daily close and never loosens.
- **Guards:** 5-bar cooldown after a losing close (`risk.cooldown`) and a
  2%-of-balance daily realised-loss limit (`risk.dailyLoss`, UTC day).

Parameters (`donchianPeriod`, `stopAtr`, `trailAtr`, `riskPct`) are declared
in the document and can be swept with `parameterOverrides`.

## Backtest

- **Market / timeframe:** BTC/USDT, daily bars, 2020-01-01 → 2025-12-31
  (2,192 bars). The first ~200 bars are EMA warm-up.
- **Data:** Binance public daily klines from
  `https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=1d`,
  downloaded 2026-12-24 and replayed on the `SIM` venue. The document
  therefore names `bx-market:v2/SIM/BTCUSDT`: from my network the live
  Binance REST endpoint answers HTTP 451 (restricted location), so the
  archived public klines are imported into a local catalog instead of
  fetched through the adapter. Anyone can re-download the same public
  series; the CSV I used hashes to
  `sha256 8f48165b63c1e6ac6c8379e333442dca8645b465c745968f7df6eac11ea3255a`
  (header `timestamp,open,high,low,close,volume`, unix-ms timestamps,
  2,192 rows). Note Binance may revise recent bars; older bars are stable.
- **Account:** 100,000 USDT starting balance, cash account, simulated
  fills with the venue's default fee/slippage model (taker commission
  visible in `result.json` fills: 168.53 USDT total).
- **Engine:** commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`,
  .NET SDK 10.0.405, Ubuntu 24.04.5 LTS.

### Result (`result.json`, run `turtle-regime-breakout-btc-daily`)

| Figure | Value |
| --- | --- |
| Orders / positions | 28 / 14 (all closed) |
| Win rate | 64.3% (9 winners, 5 losers) |
| Final account value | 108,338.23 USDT (+8.34%) |
| Fees paid | 168.53 USDT |
| Max drawdown | 2,718.39 USDT (2.57%) |
| Sharpe / Sortino | 0.62 / 0.90 |
| Profit factor | 4.50 |
| Expectancy | +595.59 USDT per position |
| Average duration | ≈ 40 days |

Honest caveats: this is one in-sample window on one asset, long-only, with
only 14 trades — the sample is small and 2020–2025 contains two strong BTC
bull regimes that flatter any trend system. The parameters are round,
textbook values (55-day Donchian, 50/200 EMA, 2.5/3 ATR), not fitted to
this window, but the result should still be read as "the rules behave as
intended and survive fees", not as a promise. Past backtest performance
does not guarantee future results; this is not investment advice.

## Reproduce

From the repository root, with the .NET 10 SDK installed:

```bash
# 1. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/agillian281-bot-turtle-regime-breakout/strategy.json

# 2. Prepare a catalog: SIM instrument + the daily bars described above
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1d-2020-2025.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/day/1/last/provider \
  --timestamp-format unix_ms

# 3. Run the backtest; reports/turtle-regime-breakout-btc-daily/result.json
#    should match the figures above
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/agillian281-bot-turtle-regime-breakout/backtest.json \
  --output ./reports
```

`backtest.json` points `payload.documentPath` at the submitted
`strategy.json` and reads the daily series from `./catalog`, relative to
the repository root.

## AI use

AI tools were used to draft and check this submission; the strategy was
run, validated and backtested by me with the commands above, and the
reported figures are the Engine's own output from that run.

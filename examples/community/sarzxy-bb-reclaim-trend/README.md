# Bollinger reclaim in an uptrend

Community-strategy submission for the Bytex hackathon by @sarzxy.

## Idea

Extreme hourly dips inside a longer uptrend tend to snap back. This long-only
strategy waits for a statistically stretched dip — a close below the lower
Bollinger band at 3 sigma, which is rare — and buys only when the close
crosses back above that band while price is still above EMA(200). The trend
filter keeps it out of falling markets, where "cheap" keeps getting cheaper;
the reclaim cross avoids catching the dip while it is still falling.

## Rules

- **Market / timeframe:** BTCUSDT, 1-hour bars (Coinbase BTC-USD hourly
  candles imported as SIM BTCUSDT bars; prices unchanged).
- **Entry:** close crosses above the lower Bollinger band (period 20,
  k = 3.0) **and** close > EMA(200), evaluated at bar close, only when flat,
  and not within 24 bars after a losing position closes.
- **Sizing:** 25% of balance per entry, one position at a time.
- **Exit:** stop 2×ATR(14) below entry, target 2R, 72-bar time stop,
  whichever comes first. No trailing stop.

Parameters are conventional round numbers (BB 20/3σ, EMA 200, 2 ATR, 2R).
A small sensitivity check over k ∈ {2.5, 2.8, 3.0, 3.5} × ATR stop
∈ {1.5, 2, 2.5} on the same data gave end balances from 94,978 to
100,955 USDT; the submitted defaults are the best of that grid, so treat
the headline as mildly optimistic, not as an edge claim.

## Engine result (honest headline)

Run 2026-12-28 on engine commit `0cc833d` with .NET SDK 10.0.405.
Data: Coinbase public BTC-USD 1h candles, 2024-01-01 00:00 UTC →
2026-12-28 00:00 UTC (26,202 bars, `btc-usd-1h.csv`, SHA-256
`17617b50283775b1acae7ffe877b6b1a74d664cac767cee866d53defd98211bf`).
Fees 0.10% maker/taker, slippage 0 (SIM fills at bar prices).

| Figure | Value |
|---|---|
| Start / end balance | 100,000 → 100,955.47 USDT (+0.96%) |
| Closed positions | 66 (29 winners, 37 losers, win rate 43.9%) |
| Profit factor | 1.07 |
| Max drawdown | 3,481.47 USDT (3.41%) |
| Fees paid | 3,325.79 USDT |
| Sharpe / Sortino | 0.12 / 0.16 |

Buy-and-hold over the same window was about +15%, so this strategy
underperformed simply holding BTC while taking far less drawdown. The
submission is the reproducible document, validation and risk rules — not
a profit claim.

## Reproduce

From this directory, with the engine repo checked out:

```sh
dotnet run --project <repo>/src/Bytex.Cli -- catalog add-instrument --path ./catalog --file btcusdt-sim.json
dotnet run --project <repo>/src/Bytex.Cli -- catalog import-csv --path ./catalog --file btc-usd-1h.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider --timestamp-format unix_ms
dotnet run --project <repo>/src/Bytex.Cli -- documents validate --document ./strategy.json --catalog ./catalog
dotnet run --project <repo>/src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

`documents validate` reports: valid (0 warnings). The backtest writes
`reports/sarzxy-bb-reclaim-trend/result.json`; the submitted `result.json`
is that file from the run above.

AI assistance was used to build and verify this submission; the figures
come from running the Engine on the included dataset.

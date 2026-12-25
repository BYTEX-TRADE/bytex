# Weekend calendar hold — naomi448

> Parameters below were locked on 25 Dec 2026 BEFORE the first backtest
> run. One shot: no tuning after seeing the result, no variant picking.

## Idea
A pure calendar-effect test, distinct from rolling-window strategies:
does simply holding BTC over the weekend (when traditional markets are
closed and crypto trades thin) earn a drift worth its fees? No trend,
RSI, breakout, EMA, VWAP, Donchian, squeeze, reclaim, or z-score input
is used — the only entry signal is the clock. This is a testable
hypothesis, not a claim of edge. (Weekend appeared in only 1 of 424
community-strategy PR titles at recon on 22 Dec 2026.)

## Rules (BTCUSDT spot, 1h bars, long only)
- Entry: market buy on the Saturday 00:00–01:00 UTC bar, every week,
  only when flat. No price condition at all.
- Sizing: 20% of free balance per trade (`percentOfBalance`).
- Exit: 48-bar time stop (flat around Monday 01:00 UTC, i.e. hold the
  weekend), protective stop 4×ATR(14) below entry, target 3R.
- Cooldown: 96 bars after any close (prevents same-weekend re-entry).

## Data
Binance public archive (`data.binance.vision`), BTCUSDT spot 1h klines,
monthly files 2023-01 … 2025-12. Each file's SHA-256 verified against
its official `.CHECKSUM` — 36/36 matched. Converted CSV 26,303 bars,
2023-01-01 00:00 → 2025-12-31 23:00 UTC, SHA-256
`52947ebc7edbc4a246dc8e70959e67cc5927692e55e4e7605e97f1a89472de52`.
No data files redistributed; fetch from the same public archive.

## Reproduce (Engine commit 9a6856b11a0cf7aad80eb03e0866953200437563)
```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 1
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/naomi448-weekend-calendar-hold/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/naomi448-weekend-calendar-hold/backtest.json \
  --output ./reports
```
Config pins: 100,000 USDT start, `ohlcPath`, one-tick slippage
(`probSlippage: 1`, `fillModelSeed: 42`), 0.10% fee per fill.

## Result (Engine output, reported as-is — slightly positive)
Period 2023-01-01 → 2025-12-31, 26,303 hourly bars, 100,000 USDT start,
156 weekend holds (one per week):

| Metric | Value |
| --- | --- |
| Orders | 597 |
| Closed positions | 156 (78 winners / 78 losers) |
| Win rate | 50.0% |
| Ending balance | 101,460.67 USDT |
| PnL | +1,460.67 USDT (+1.46%) |
| Fees paid | 6,339.85 USDT |
| Max drawdown | 6,024.76 USDT (5.76%) |
| Profit factor | 1.06 |
| Sharpe | 0.13 |

Gross of fees the weekend drift was about +7,801 USDT; the 0.10%-per-fill
fee assumption consumed most of it at weekly frequency. Parameters were
locked before the run and not changed after seeing the result.
`documents validate`: valid (0 warnings), first attempt.

## Disclosure
AI assistance was used to draft this strategy, README and PR text.
Validate/backtest commands were run and results checked before any
submission, Ubuntu 24.04.5 LTS x86_64 (VM), .NET SDK 10.0.405.
No profitability claim is made.

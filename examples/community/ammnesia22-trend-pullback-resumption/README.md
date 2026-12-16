# Trend Pullback Resumption

Author: [@ammnesia22](https://github.com/ammnesia22)

A long-only 4h strategy document. It waits for a pullback inside an
existing uptrend to resume instead of buying the first dip or chasing
a fresh breakout.

## Rules

- **Watching:** price closes above EMA100 and RSI14 dips below 50 -
  the pullback is armed.
- **Entry:** RSI14 reclaims 50 while price still holds above EMA100;
  buy at market, sized to risk 0.5% of the balance to the EMA100 level
  and capped at 25% of the balance.
- **Protection:** stop 3.0 x ATR14 below entry, trailing 3.0 x ATR14
  behind the close.
- **Exit:** close back below EMA100 (trend break), or the trailing stop.
- **Instrument:** BTCUSDT (SIM market in the document), 4h bars.

## Why this shape

The bundled examples cover a plain EMA cross and a support bounce.
This document combines a slower trend filter with a momentum reclaim
so entries only happen when both direction and timing agree, and it
uses the phase machine (watching -> armed -> manage) so a reclaim is
only traded after a real pullback, not on every RSI cross.

## Engine backtest

`backtest.json` in this folder is the engine backtest configuration
and `result.json` is the unedited engine output for it, run on public
Binance BTCUSDT 4h bars from 2023-11-01 to 2026-12-15 UTC imported
into a local catalog (6,841 bars; the SIM instrument definition comes
from the bundled sample catalog). Starting balance 10,000 USDT.

| Metric (Bytex engine) | Value |
| --- | ---: |
| Ending balance | 12558.27 USDT |
| Total return | 25.58% |
| Trades | 75 |
| Win rate | 34.67% |
| Profit factor | 2.143 |
| Max drawdown | 5.36% |
| Sharpe (annualized) | 1.109 |
| Commissions | 371.13 USDT |

An independent Python sanity backtest on the same public data
(warm-up from 2023-11-01, trading 2024-01-01 to 2026-12-15 UTC,
0.10% fees and 0.05% slippage per side, signals on bar close filled at
next bar open), with a disclosed parameter sweep, lives at
https://github.com/ammnesia22/bytex-hackathon-prep/tree/main/backtest
It returned +7.66% over 86 trades; sizing, fill and trailing-stop
details differ from the engine, so the numbers are not expected to
match. Parameters were chosen from that disclosed in-sample sweep, so
both results carry overfitting risk.

## Reproduce it yourself

From the repository root, after downloading public Binance BTCUSDT 4h
klines for 2023-11-01 to 2026-12-15 UTC into `btcusdt-4h.csv` with
columns `timestamp,open,high,low,close,volume` (timestamp in Unix
milliseconds; the exact download script used is in the staging
repository workflow linked above):

```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ammnesia22-trend-pullback-resumption/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog-ammnesia22 5000
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog-ammnesia22 --file btcusdt-4h.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/minute/240/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ammnesia22-trend-pullback-resumption/backtest.json --output ./reports
```

## Risk note

Example strategy for education and engine testing, not financial
advice. Past backtest results do not predict future returns.

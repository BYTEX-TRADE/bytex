# US-session Supertrend flip (Kuriare7Rz)

Community-strategy submission for the Bytex hackathon: a long-only BTC
strategy document, submitted with its full Engine result and the exact
dataset needed to reproduce it from this PR alone.

| File | What it is |
| --- | --- |
| `strategy.json` | Engine v2 strategy document (rules below) |
| `backtest.json` | Runnable Engine backtest configuration |
| `btc-usd-1h.csv` + `btcusdt-sim.json` | Exact 2,688-bar dataset and SIM instrument |
| `result.json` | Engine JSON result from that configuration |
| `README.md` | Rules, figures, hashes and reproduction commands |

## Idea

Most Supertrend flips on hourly BTC happen in thin overnight hours and
whipsaw. This document only takes a flip while the US cash session is
actually providing volume, and only when ADX says a trend exists at all.
The session gate and the trend gate are the strategy; the Supertrend
itself is deliberately conventional.

## Rules

- **Flip:** hourly close crosses above Supertrend(10, x3) at bar close.
- **Trend gate:** ADX(14) >= 20.
- **Session gate:** bar time inside 13:00-21:00 UTC, Monday-Friday
  (US cash session).
- **Sizing:** risk 1% of balance per trade (`riskPercent`), one position
  at a time, long only.
- **Exit:** stop 1.5 ATR below the Supertrend level, target 2R, trail to
  breakeven after 1R, or a 72-bar time stop, whichever comes first.

Parameters are conventional (Supertrend 10x3, ADX 20, 2R) and were not
fitted to this dataset.

## Engine result

Run 2026-12-31 on commit `3019939` with .NET SDK 10.0.100.
Data: Coinbase public BTC-USD 1h candles,
2026-09-10 00:00 UTC to 2026-12-31 00:00 UTC, imported as SIM BTCUSDT
bars (prices are BTC-USD; the SIM instrument is only the Engine
container). Dataset SHA-256:
`f24d22e57751195d77e0c5f11c734aeb99cd4cc424189c78121ea6add06b33f7`.
Fees 0.10% maker/taker, slippage 0 (SIM fills at bar prices),
starting balance 10,000 USDT.

| Figure | Value |
| --- | --- |
| Orders | 29 |
| Positions | 8 (7 closed, 1 open at end) |
| Win rate (closed) | 14.3% (1 winner, 6 losers) |
| PnL | -424.78 USDT (-4.25%) |
| Realized / unrealized | -556.82 / +132.04 USDT |
| Fees | 63.38 USDT |
| Max drawdown | 687.69 USDT (6.83%) |
| Sharpe / Sortino | -1.92 / -2.16 |
| Profit factor | 0.05 |

Honest read: this is a negative result, and it should be. BTC fell from
about 78,300 to about 51,000 over the window (roughly -35%); a long-only
trend strategy losing 4.25% with a 6.83% max drawdown is capital
preservation, not an edge. The session + ADX gates kept it out of most
of the downtrend (only 8 positions in 112 days), but the flips it did
take mostly failed. Anyone reusing this should treat the gates as a
filter to combine with a short side or a regime switch, not as a
standalone money maker. No parameter was tuned after seeing this result.

## Reproduce

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kuriare7rz-us-session-supertrend/strategy.json

dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  -p ./catalog-kuriare \
  -f examples/community/kuriare7rz-us-session-supertrend/btcusdt-sim.json

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  -p ./catalog-kuriare \
  -f examples/community/kuriare7rz-us-session-supertrend/btc-usd-1h.csv \
  -k bars -i bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_s

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/kuriare7rz-us-session-supertrend/backtest.json \
  --output ./reports
```

`documents validate` reports: valid, 0 warnings. The backtest writes
`reports/kuriare7rz-us-session-supertrend/result.json`, which should
match the submitted `result.json` figures above.

GitHub: @Kuriare7Rz. This document and README were drafted with AI
assistance; the validation and backtest numbers are real Engine output
from the commands above.

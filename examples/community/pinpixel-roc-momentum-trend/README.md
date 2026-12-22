# ROC momentum trend — community strategy

An original strategy document (JSON, schema 2.0) for the DoraHacks Bytex
hackathon Community strategy track. It buys rate-of-change momentum thrusts
only in a trending regime, with complete risk exits. Long-only, one position
at a time. No engine code is changed.

## Trading idea

Momentum entries churn fees when they fire in chop. This document combines
three independent gates before any order:

1. **Momentum trigger** — Rate of Change (ROC, period 30) above +0.3%:
   price has moved decisively over the last 30 bars.
2. **Regime filter** — ADX(14) above 20 (a trend exists) **and** close above
   EMA(100) (the trend is up). Thrusts are only bought with the trend.
3. **Cooldown** — no new entry for 30 bars after any position closes, so a
   persistent thrust cannot re-trigger every bar and bleed commissions.

## Entry and exit rules

- **Market / input:** SIM BTCUSDT, 1-minute bars
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`), evaluated at bar
  close. No lookahead: indicators use closed bars only.
- **Entry:** market buy 0.25 BTC when all three gates pass and flat
  (`onlyWhenFlat`), then the document moves to the manage phase.
- **Stop:** 1.5 × ATR(14) below the fill price.
- **Target:** 2R (twice the entry-to-stop distance).
- **Trail:** stop moves to breakeven after +1R.
- **Time stop:** position closes after 240 bars regardless.
- **Cooldown:** 30 bars after any close before the next entry.
- **Sizing:** fixed 0.25 BTC per trade, one position at a time.

## Reproduce the run

Engine commit `9a6856b11a0cf7aad80eb03e0866953200437563`, Ubuntu 24.04.5 LTS
x86_64, .NET SDK 10.0.405. Data is the repository's synthetic sample catalog
(not real market data, no redistribution issue): 5,000 one-minute bars,
2025-01-01T00:01:00Z to 2025-01-04T11:20:00Z, starting balances
1,000,000 USDT + 10 BTC, simulated venue with its default taker commissions
and `ohlcPath` bar execution. Catalog file checksums (SHA-256) from the run
below: bars segment
`8d2e2f1320f93395402d33a58aa51d4eda611dfa825ec61121c12e805019f747`,
instrument `1609235db73fe2f6091842c8ee0a6834e39d9e16f8c3a51e27835f711cb1fe3a`.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/pinpixel-roc-momentum-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/pinpixel-roc-momentum-trend/backtest.json --output ./reports
```

Validation result: `ROC momentum trend: valid (0 warnings)`.
The engine writes `reports/pinpixel-roc-momentum-trend/result.json`; the copy
from the run reported here is submitted as `result.json` beside this README.
A rerun reproduced every figure exactly (only run timestamps and elapsed
time differ in the JSON).

## Reported result (honest, negative)

Figures a reviewer can check in `result.json` (USDT):

| Metric | Value |
| --- | --- |
| Orders / closed positions | 159 / 53 |
| Win rate | 22.6% (12 winners, 41 losers) |
| PnL | -1,522.76 USDT (-0.15%) |
| Fees | 1,417.49 USDT |
| Max drawdown | 1,547.57 USDT (0.15%) |
| Profit factor | 0.22 |
| Expectancy | -28.73 USDT per position |
| Ending balance | 998,477.24 USDT |

This strategy **loses money on the sample data**, almost entirely to
commissions: 1,417.49 USDT of fees against -1,522.76 USDT PnL. That is
reported as-is; the entry is a reproducible, risk-managed document, not a
profitability claim. The sample catalog is synthetic and only 5,000 bars, so
no live-market conclusion should be drawn either way. On 1-minute bars the
fee load dominates any signal of this kind — a longer timeframe is the first
thing a follow-up should change.

## Parameter neighbourhood (same data, one change at a time)

| Change | Positions | Win rate | PnL (USDT) | Fees (USDT) | Profit factor |
| --- | ---: | ---: | ---: | ---: | ---: |
| Baseline (ROC > 0.3%, ADX > 20) | 53 | 22.6% | -1,522.76 | 1,417.49 | 0.22 |
| ROC threshold 0.2% | 57 | 21.1% | -1,740.72 | 1,525.20 | 0.19 |
| ROC threshold 0.5% | 36 | 27.8% | -916.97 | 958.60 | 0.27 |
| ADX minimum 15 | 61 | 26.2% | -1,607.63 | 1,628.41 | 0.26 |
| ADX minimum 25 | 44 | 29.5% | -1,174.22 | 1,177.62 | 0.28 |

Every neighbour also loses, and stricter gates mainly help by trading less.
No parameter was tuned to a positive result; the baseline above is the
submitted configuration. Selection bias note: the gates and thresholds were
chosen from standard textbook values before running, and the neighbourhood
was checked afterwards only to show the result is not a knife-edge artifact.
There is no out-of-sample claim: the only dataset used is the shipped
synthetic sample.

## AI disclosure

Yes — this document, README and backtest were produced with AI assistance
(Muse) on behalf of the account owner, following the repository's community
strategy guide. All figures come from actual engine runs at the commit
above.

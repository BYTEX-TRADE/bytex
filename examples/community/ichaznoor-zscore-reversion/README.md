# Z-score reversion with ranging filter

Mean-reversion strategy document (Engine v2 format) for ranging markets.

## Idea

Buy an oversold stretch only when it is ending and the market is not trending:

- **Entry**: 200-bar z-score of close recovers into the −2.0 to −1.7 band,
  ADX(14) below 25 (ranging, not trending), RSI(14) below 45 (not already
  hot), and a 240-bar cooldown after any close has elapsed. Market buy
  0.25 BTC, only when flat.
- **Exit**: z-score rises above +0.5 (reversion complete), market close.
- **Risk rules** (`risk.exit`, resting orders at the venue): protective stop
  0.5% below the fill, target 2% from entry, 480-bar time stop — whichever
  comes first. One position at a time, fixed size, no averaging down.

The ADX filter is the point: the same z-score entry in a trending market is
catching a falling knife; in a ranging market it is buying the lower edge of
the range. The cooldown stops the strategy re-entering the same stretch
repeatedly and paying taker fees each time. The protective stop was added
after real-data backtests (below) showed a few unbounded losers dominating:
win rate near 47% but profit factor 0.15 without it.

## Market and data

- Instrument: `bx-market:v2/SIM/BTCUSDT`, 1-minute last-price bars.
- Submitted `result.json`: the engine's synthetic sample catalog, generated
  locally, no venue account:
  `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000`
  (20,000 bars, 2025-01-01T00:01Z to 2025-01-14T21:20Z, deterministic
  generator).
- Starting balances: 1,000,000 USDT + 10 BTC, cash account, simulated venue
  default fees/fills (0.1% maker/taker). Engine commit
  `3019939dab7045b6fc9102ba1a93f1e6407f760e`.

## Reproduce

From the repository root, with this directory copied to
`examples/community/ichaznoor-zscore-reversion/`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/ichaznoor-zscore-reversion/catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ichaznoor-zscore-reversion/strategy.json
cd examples/community/ichaznoor-zscore-reversion
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

Validator output: `valid (0 warnings)`.

## Result on the synthetic catalog (result.json, checkable figures)

- Orders 91, positions 24 (all closed), win rate 62.5% (15 winners, 9 losers)
- USDT: start 1,000,000.00, end 999,835.53, PnL −164.47 (−0.02%),
  fees 835.14, max drawdown 347.89 (0.03%), profit factor 0.75

## Real market data (honest check, not the submitted result)

Same document, Binance public klines (`data-api.binance.vision`, no key)
imported into a local catalog, same balances and fees. Nov–Dec 2026 was a
hard downtrend (BTC 77,534 → 49,383), which is exactly the regime this
strategy should avoid; the ADX filter reduces but does not eliminate that.

| Dataset | Bars | Positions | Win rate | PnL (USDT) | Fees |
|---|---:|---:|---:|---:|---:|
| BTCUSDT 1m, Dec 2026 | 44,640 | 71 | 39.4% | −2,498.40 | 1,716.34 |
| BTCUSDT 1m, Nov 2026 | 43,200 | 66 | 25.8% | −4,181.37 | 2,240.41 |
| ETHUSDT 1m, Dec 2026 | 44,640 | 68 | 33.8% | −75.26 | 51.47 |
| BTCUSDT 5m, Dec 2026 | 8,928 | 16 | 12.5% | −895.21 | 386.38 |
| BTCUSDT 15m, Dec 2026 | 2,976 | 5 | 40.0% | +157.91 | 123.13 |

For comparison, the first version without the protective stop lost
−4,326.80 (BTC Dec 1m), −5,133.91 (Nov), −4,584.53 (5m) and −2,983.26
(15m) on the same data, so the stop cuts the damage in every dataset but
does not make a ranging strategy profitable in a downtrend. Fees are a
large share of the loss at 1-minute bars; longer timeframes lose less.

Parameter robustness (BTCUSDT 1m Dec 2026, one change at a time, no
cherry-picking): zPeriod 100 → −3,145.26, 300 → −2,214.54; adxMax 20 →
−1,644.47, 30 → −3,103.88; stopPercent 0.3 → −2,783.21, 1.0 → −3,128.46.
Every neighbour is also negative in this regime, and stricter ranging
(adxMax 20) is consistently less bad, which matches the idea.

Honest note: these figures prove the document runs, the filters and risk
rules behave as described, and how it fails — not that it makes money live.

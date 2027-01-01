# Z-score reversion with ranging filter

Mean-reversion strategy document (Engine v2 format) for ranging markets.

## Idea

Buy an oversold stretch only when it is ending and the market is not trending:

- **Entry**: 200-bar z-score of close is recovering through the −2.0 to −1.7 band,
  ADX(14) below 25 (ranging, not trending), RSI(14) below 45 (not already hot),
  and a 240-bar cooldown after any close has elapsed. Market buy 0.25 BTC, only when flat.
- **Exit**: z-score rises above +0.5 (reversion complete), market close.

The ADX filter is the point: the same z-score entry in a trending market is
catching a falling knife; in a ranging market it is buying the lower edge of
the range. The cooldown stops the strategy re-entering the same stretch
repeatedly and paying taker fees each time (an earlier version without it
took 235 positions and lost 9,135 USDT to 8,100 USDT of fees on the same data;
with the filter and cooldown it takes 23).

## Market and data

- Instrument: `bx-market:v2/SIM/BTCUSDT`, 1-minute last-price bars.
- Data: the engine's synthetic sample catalog, generated locally, no venue account:
  `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000`
  (20,000 bars, 2025-01-01T00:01Z to 2025-01-14T21:20Z, deterministic generator).
- Starting balances: 1,000,000 USDT + 10 BTC, cash account, simulated venue
  default fees/fills. Engine commit `3019939dab7045b6fc9102ba1a93f1e6407f760e`.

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

## Result (result.json, checkable figures)

- Orders 46, positions 23 (all closed), win rate 60.9% (14 winners, 9 losers)
- USDT: start 1,000,000.00, end 1,000,132.96, PnL +132.96 (+0.01%),
  fees 806.93, max drawdown 307.78 (0.03%), profit factor 1.37, expectancy +5.78

Honest note: this is synthetic random-walk data, so the figures prove the
document runs and the filters behave as described, not that the strategy
makes money live.

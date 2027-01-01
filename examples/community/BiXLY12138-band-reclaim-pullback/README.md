# Band reclaim pullback

A long-only pullback strategy as a BYTEX strategy document (JSON, no C#).
It buys deep dips inside an uptrend and only when the dip is already
recovering, instead of catching the fall or chasing breakouts.

## Idea

Most pullback entries fire while price is still falling through a band.
This one waits for the **reclaim**: the close first drops below the lower
3-sigma Bollinger band (a statistically deep dip on 1-minute bars) and
then closes back above it. Three filters keep it out of bad regimes:

- **Trend**: close above the 240-bar EMA, so dips are bought only inside
  an uptrend.
- **Calm**: ADX(14) below 30, so a strong directional sell-off is not
  mistaken for a dip.
- **Cooldown**: 120 bars with no entry after any position closes, so one
  choppy stretch cannot produce a cluster of trades.

## Rules

| Part | Rule |
| --- | --- |
| Market / input | `SIM/BTCUSDT` spot, 1-minute last-price bars |
| Entry | Close crosses back above Bollinger(20, 3σ) lower band, close > EMA(240), ADX(14) < 30, cooldown clear, flat only |
| Sizing | 5% of free quote balance per trade (hard cap 5%) |
| Stop | 2 × ATR(14) below entry |
| Target | 2R |
| Time stop | 480 bars |
| Cooldown | 120 bars after any close |

All numbers are document parameters (`bbPeriod`, `bbK`, `trendPeriod`,
`adxMax`, `atrMult`, `balancePct`) and can be swept with
`parameterOverrides` in the backtest config.

## Reproduce the reported run

Engine commit: `3019939dab7045b6fc9102ba1a93f1e6407f760e` (Engine 1.0.3),
.NET SDK 10.0.405, Linux x86_64.

Data is the repository's own synthetic sample catalog, so no download or
account is needed: `TestData.RandomWalkBars`, seed 7, start price
50,000 USDT, 20,000 one-minute bars from 2025-01-01T00:01Z. This is
generated data for checking the mechanics, not evidence about any real
market.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/BiXLY12138-band-reclaim-pullback/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/BiXLY12138-band-reclaim-pullback/backtest.json \
  --output ./reports
```

The validator reports `valid (0 warnings)` with and without the catalog.
The backtest writes `reports/band-reclaim-pullback/result.json`; the copy
submitted here is that file. Running it twice gives identical figures
(only the run timestamps and elapsed time differ).

## Reported figures (USDT)

Starting balance 1,000,000 USDT, no starting BTC, maker/taker fee 0.1%
from the sample instrument definition.

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z → 2025-01-14T21:20Z (20,000 bars) |
| Positions | 28 closed, 0 open (19 winners, 9 losers, 67.9% win rate) |
| Orders | 84 |
| Ending balance | 1,001,793.26 USDT |
| Net PnL | +1,793.26 USDT (+0.18%), all realized |
| Fees paid | 2,810.28 USDT |
| Max drawdown | 1,212.93 USDT (0.12%) |
| Profit factor | 1.84 |

Honest caveat: on a synthetic random walk, fees are the main opponent —
an earlier 2σ version traded 123 times and lost 2.36% almost entirely to
fees. The 3σ band plus cooldown exists to trade less. Treat the profit
as "the mechanics work and survive fees on this seed", not as an edge
claim; it needs real archived data before anyone risks money on it.

## AI disclosure

This strategy was written with AI assistance and then actually run:
document validation, the backtest above (twice, deterministic figures),
and a small parameter sweep are all from real local runs on the commit
named above.

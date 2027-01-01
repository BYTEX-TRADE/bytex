# Fibonacci golden-zone pullback

A long-only pullback entry for BTC/USDT: in an established EMA uptrend, wait
for price to retrace into the Fibonacci "golden zone" (the 0.5–0.618
retracement of the recent swing range) and buy only when it reclaims the 0.618
level with RSI turning back up. The stop sits below the 0.786 level — if price
gets there, the retracement has failed and the idea is wrong, so the exit is
structural rather than a fixed percentage.

## The idea

Trend pullbacks that hold at the 0.618 retracement are a classic continuation
setup, but buying every touch of the level catches falling knives. This
document therefore asks for four things at once:

1. **Trend**: EMA(30) above EMA(240) and the close above EMA(240), so the
   pullback is against a rising 4-hour-scale trend, not a downtrend.
2. **Location**: the close is still below the 0.382 retracement of the last
   240 bars' range — price really has pulled back, it is not chasing a high.
3. **Reclaim**: the close crosses back above the 0.618 level on a bar close,
   so buyers have actually defended the golden zone.
4. **Momentum turn**: RSI(14) is back above 45, so the reclaim is not a dead
   bounce inside a still-falling market.

## Market, data and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (spot, cash account).
- Candle series: 1-minute bars, `last` price.
- Data: **generated, not archived.** The engine's own example generator writes
  a seeded random walk, so the run is reproducible on any machine:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

That writes instrument `bx-market:v2/SIM/BTCUSDT` and 20,000 one-minute bars
to `./catalog` with `startPrice = 50000` and `seed = 7` (see
`examples/Bytex.Examples/TestData.cs`, `RandomWalkBars`). The window covered
is 2025-01-01T00:01Z to 2025-01-14T21:20Z. No external data is needed.

## Rules

| | |
| --- | --- |
| Entry | EMA(30) > EMA(240), close > EMA(240), close crosses above the 0.618 retracement of the 240-bar range, close still below the 0.382 retracement, RSI(14) > 45 |
| Size | 0.75% of balance risked between entry and the stop |
| Stop | 0.786 retracement level minus 0.25 × ATR(14) |
| Target | 2R |
| Trail | stop to breakeven once 1R is reached |
| Time stop | 180 bars |
| Account guards | one position at a time, 12-bar cooldown after a losing close, 2% daily loss cap |

Parameters are exposed on the document (`rangeLookback`, `trendFast`,
`trendSlow`, `rsiTrigger`, `stopBufferAtr`, `riskPct`, `timeStop`) so a sweep
can vary them without editing the graph.

## Reproduce the run

From the repository root, with the catalog written as above:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/pangeran144-fib-golden-zone/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/pangeran144-fib-golden-zone/backtest.json --output ./reports
```

The run was made on engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`
with `backtest.json` exactly as committed (document defaults, no parameter
overrides). `result.json` in this directory is the engine's own output for
that run. The validator reported `valid (0 warnings)`.

## What the run says

| Figure | Value |
| --- | --- |
| Iterations | 20,000 |
| Orders | 37 |
| Positions | 12 (all closed) |
| Win rate | 41.7% (5 winners, 7 losers) |
| Average hold | 1 h 12 m |
| Ending balance | 99,349.30 USDT from 100,000.00 |
| Realised P&L | -650.70 USDT (-0.65%) |
| Commissions | 2,391.48 USDT |
| Max drawdown | 1,206.89 USDT (1.20%) |
| Profit factor | 0.57 |
| Expectancy | -54.22 USDT per trade |

The honest reading: **on this seeded random walk the entries are gross-positive
and the fees decide it.** Gross P&L before commissions is about +1,741 USDT
over 12 round trips; at the simulated venue's fee rate on positions sized to
risk 0.75% against a stop one retracement step away, commissions come to
2,391 USDT and the run ends 651 USDT down. A random walk has no real
retracement structure to exploit, so this says little about live markets — but
it does say the rule set only survives where fees are materially lower, the
timeframe is longer, or the stop is wider. That is the finding worth
publishing rather than tuning parameters until the seed agrees.

## Disclosure

This strategy document and README were drafted with AI assistance and then
validated and backtested by actually running the commands above; every figure
quoted comes from that run's `result.json`.

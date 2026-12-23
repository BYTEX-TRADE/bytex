# VWAP reclaim, trend-gated, session-only

Long-only JSON strategy document (schema 2.0) for the DoraHacks community
strategy track. Drafted with AI assistance; every number below is from an
actual engine run on 23 Dec 2026, reproduced twice with identical results.

## Idea

VWAP is the day's fair-value line. A close that reclaims VWAP from below is a
small, well-defined invalidation event: if price loses VWAP again, the idea is
wrong. The strategy only takes that reclaim when the market can actually
follow through:

- **Reclaim trigger:** close crosses above the daily VWAP (`ind.vwap`),
  confirmed at bar close.
- **Trend gate:** ADX(14) >= 18. In a flat market VWAP reclaims are noise, so
  the strategy does nothing there however clean the cross looks.
- **Not stretched:** RSI(14) < 65, so it does not chase a reclaim that has
  already run.
- **Liquid hours only:** entries only between 07:00 and 20:00 UTC
  (`cond.time.window`), avoiding the thin overnight book.
- **Cooldown:** 60 bars with no new entry after a losing position closes
  (`risk.cooldown`).

## Risk rules

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (retarget the instrument
  ref to trade another symbol; the graph does not change).
- Sizing: risk 0.5% of balance per trade (`riskPercent`), hard-capped at 10%
  of balance notional (`maxPercentOfBalance`). The cap matters: with the stop
  anchored near VWAP, uncapped risk-percent sizing produced oversized
  positions and fee drag in testing (see sensitivity notes).
- Stop: anchored at VWAP minus 2.5 x ATR(14) — losing VWAP by a volatility
  buffer is the invalidation, not an arbitrary percent.
- Target: 2R. Trail to breakeven after 1R. Time stop 480 bars.
- One position at a time (`onlyWhenFlat`).

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405,
Ubuntu 24.04.5 LTS x86_64. Data is the engine's deterministic sample catalog
(generated, not real market history — treat the result as a wiring and
behaviour check, not profitability evidence):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/novacronos-vwap-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/novacronos-vwap-reclaim/backtest.json --output ./reports
```

Validation: `valid (0 warnings)`, with and without `--catalog`.

## Result (result.json)

20,000 one-minute bars, 2025-01-01T00:01Z to 2025-01-14T21:20Z, starting
100,000 USDT + 1 BTC, simulated venue fees as configured by the sample
catalog:

- Orders 27, positions 9 (all closed), win rate 55.6% (5W / 4L)
- Final USDT 100,188.47, PnL +188.47 (+0.19%), fees 180.41
- Max drawdown 168.88 (0.17%), profit factor 2.25, expectancy +20.94 USDT

Rerunning the same config reproduces these figures exactly.

## Sensitivity (same data, parameter overrides only)

| ADX min | RSI cap | Stop (ATR) | Positions | Win % | PnL USDT |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 18 | 65 | 1.2 | 10 | 30.0 | -122.40 |
| 18 | 65 | **2.5 (submitted)** | 9 | 55.6 | **+188.47** |
| 25 | 60 | 1.2 | 8 | 37.5 | -61.60 |
| 25 | 60 | 2.5 | 8 | 62.5 | +248.74 |
| 12 | 70 | 2.5 | 14 | 64.3 | +417.92 |

The submitted parameters are deliberately not the best row: the sample is
14 days of generated data, so picking the maximum would be curve-fitting.
The robust observation across rows is that a wider ATR stop buffer (2.5 vs
1.2) helped in every pairing, because a 1.2-ATR stop under VWAP sits inside
normal 1-minute noise and gets clipped before the reclaim can work.

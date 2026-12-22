# VWAP reclaim with trend filter

Community strategy for the Bytex DoraHacks hackathon (Community strategy track).
Long only, one position at a time, JSON strategy document (Engine v2 format), no C#.

## Idea

VWAP is the day's volume-weighted fair price. A close that reclaims VWAP from
below shows buyers taking the session back — but reclaim signals in a flat,
directionless market mostly chop. This strategy only takes the reclaim when the
market is actually trending and momentum is not already stretched:

- **Entry:** close crosses above daily VWAP (`cond.cross`, bar-close confirmed)
  AND ADX(14) > 20 (trending) AND RSI(14) < 60 (not stretched)
  AND cooldown gate open (no entry for 60 bars after a losing close).
- **Sizing:** risk 1% of balance per trade (`riskPercent`), sized off the
  VWAP-anchored stop distance with ATR input.
- **Exit (`risk.exit`):** stop at VWAP level minus 1.5×ATR(14), target 2R,
  trail to breakeven after 1R, time stop 240 bars.
- **Market / timeframe:** BTCUSDT, 1-minute bars (`bx-market:v2/SIM/BTCUSDT`
  in the submitted config; retarget the instrument ref for a live venue).

Parameters (`adxMin`, `rsiCap`, `atrMult`, `riskPct`, `cooldownBars`) are
document parameters and can be swept without editing the graph.

## Reproduce

Engine commit used while preparing this entry: `0cc833d` (2026-12-22).
From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/oyajimon-vwap-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/oyajimon-vwap-reclaim/backtest.json --output ./reports
```

`backtest.json` expects the sample catalog at `./catalog`
(`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`), starting balances
1,000,000 USDT + 10 BTC, SIM cash venue. The Engine writes
`reports/<run-id>/result.json`; copy that file next to this README as
`result.json` before submitting the PR, and check the figures below against it.

## Indicative logic check (not an Engine result)

The entry/exit logic was sanity-checked outside the Engine with a small Python
simulation on a seeded synthetic series (seed 7, 5,000 one-minute bars from
50,000, fee 0.04% per side, notional capped at 5% of balance): 9 trades,
2 wins (22.2%), PnL −778.43 USDT on 1,000,000 (−0.08%). That is a logic
smoke test on random-walk data, not evidence of edge; the Engine backtest on
the sample catalog is the number a reviewer should check.

## AI disclosure

Drafted with AI assistance (Muse), checked against the node catalog
(`ind.vwap`, `ind.adx`, `ind.rsi`, `ind.atr`, `cond.cross`, `cond.compare`,
`cond.all`, `risk.cooldown`, `act.order`, `risk.exit`) and the shipped example
documents. Validate + backtest locally before submitting; do not submit
figures you have not reproduced.

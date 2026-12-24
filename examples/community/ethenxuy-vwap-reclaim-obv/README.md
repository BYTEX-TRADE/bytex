# VWAP reclaim with OBV confirmation

Long-only JSON strategy document (Engine document format v2). No C#.

## Idea

VWAP is where the average participant of the day is positioned. Price
spending time below it and then **reclaiming** it — holding above it for
several bars, not just wicking through — is a regime change worth buying,
but only if volume agrees and the move is not already extended:

- **Reclaim, held**: close above the daily VWAP for `holdBars` (5)
  consecutive bars.
- **Volume agrees**: the slope of on-balance volume over `obvLookback`
  (20) bars is positive — accumulation, not a thin drift up.
- **Direction agrees**: ADX(14) +DI above −DI.
- **Not extended**: close still below the VWAP + `bandK` (1) sigma band,
  so the entry is near value, not chasing the top of the band.
- **Invalidation is the thesis**: the stop sits `atrMult` (0.5) ATR below
  the VWAP itself. Losing VWAP again means the reclaim failed.

## Market and timeframe

Written against BTC/USDT, 1-minute bars (`bx-market:v2/SIM/BTCUSDT` in the
submitted backtest). Nothing in the graph is BTC-specific; retargeting is
the one `marketKey` edit. On higher timeframes raise `holdBars` and
`obvLookback` proportionally.

## Entry and exit

| | Rule |
| --- | --- |
| Entry | All four conditions above true on a bar close, flat only, market buy |
| Stop | VWAP − 0.5 × ATR(14), placed by `risk.exit` as a resting order |
| Target | 2R (`targetR`) |
| Trail | Stop to breakeven after +1R |
| Time stop | 480 bars |
| Cooldown | No new entry for 60 bars after a losing close |
| Daily cap | No new entry once the UTC day's realised loss reaches 1% of balance |

## Position sizing and risk

`riskPercent` sizing at `riskPct` = 0.25% of balance risked against the
VWAP stop, with a hard ceiling of 2% of balance per order
(`maxPercentOfBalance`) — the ceiling matters because a reclaim entry can
sit very close to VWAP, which would otherwise make the risk-based size
very large. One position at a time (`onlyWhenFlat`, plus the entry phase
is inactive while a position is open).

All thresholds are named parameters (`holdBars`, `bandK`, `obvLookback`,
`atrMult`, `targetR`, `riskPct`) so the document can be swept without
editing the graph.

## Reproduce the submitted run

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK
10.0.405, Ubuntu 24.04.5 LTS x86_64.

Data is the repository's seeded sample catalog — synthetic 1-minute bars,
not market data. Regenerate it exactly:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 30000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ethenxuy-vwap-reclaim-obv/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ethenxuy-vwap-reclaim-obv/backtest.json --output ./reports
```

`backtest.json` is the runnable configuration: SIM venue, cash account,
starting balances 1,000,000 USDT + 10 BTC, the 30,000-bar sample catalog
(2025-01-01T00:01Z → 2025-01-21T20:00Z), default parameters, no seed
override beyond the sample catalog's own. `result.json` is the Engine's
JSON output of that run (`reports/vwap-reclaim-obv/result.json`).

## Result figures to check

From `result.json` (USDT unless stated):

- Orders 307, positions 94 (93 closed, 1 open at the end)
- Win rate 54.8% (51 winners / 42 losers), average duration 3h32m
- Realised PnL +9,755.72, unrealised +52.80, fees 3,768.96
- Ending USDT balance 989,552.76 (the open position holds the rest as BTC)
- Max drawdown 651.07 (0.07%), profit factor 3.29

Honest note: this is seeded synthetic data with a strong drift, so the
profit figure says the mechanics work, not that the strategy has a live
edge. Fees are about 28% of gross profit even at a 2%-of-balance order
ceiling — on real 1-minute data the same churn would cost more, which is
why the sizing ceiling and the hold requirement are there. Treat the
backtest as a reproducibility check, not a performance claim.

## Disclosure

AI tools were used to draft the strategy document and this README. The
document was validated (`documents validate`, with and without
`--catalog`: valid, 0 warnings) and backtested locally as shown above;
the figures in `result.json` are from that run.

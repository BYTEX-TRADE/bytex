# Krajan trend pullback

A long-only pullback strategy as a version 2 strategy document — no C#.
Named after Krajan, the hamlet in Ponorogo, East Java where I live; the idea
is the village one: only join the road when it is already going your way,
and only step on when it comes back to you.

## The idea

Trend-following entries at breakouts pay the spread at the worst moment.
This document instead waits for three things at once on 1-minute bars:

1. **Trend**: EMA(21) above EMA(55) — the road goes up.
2. **Pullback**: the close is above EMA(21) but within 0.4% of it — price
   came back to the fast average instead of running away from it.
3. **Recovery**: RSI(14) back above 50 — momentum has turned up again
   inside the pullback, not merely stopped falling.

## Entry, exit, sizing, risk

- Entry: market buy when all three conditions hold at a bar close, only
  while flat (`onlyWhenFlat`), phases move entry → manage on fill and back
  on close, so it repeats.
- Sizing: `riskPercent` 0.5% of balance at the stop, with a hard ceiling
  of 10% of balance notional (`maxPercentOfBalance`) so a near stop can
  never stake the account.
- Stop: under the 20-bar range low (excluding the current bar), buffered
  by 0.5 × ATR(14).
- Target: 2R. Trail: to breakeven after 1R. No time stop.

Parameters (`fastEma`, `slowEma`, `pullbackPct`, `rsiTrigger`, `riskPct`,
`atrBuffer`) are document parameters, so a sweep can vary them without
editing the graph.

## Run it

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/rumangsanya-krajan-trend-pullback/strategy.json
# valid (0 warnings)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/rumangsanya-krajan-trend-pullback/catalog 5000
cd examples/community/rumangsanya-krajan-trend-pullback
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

`backtest.json` is the SIM cash account (1,000,000 USDT + 10 BTC) over the
`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` series from `./catalog`
(the engine's synthetic sample catalog, 5,000 one-minute bars,
2025-01-01 to 2025-01-04 UTC; paths are relative to this directory).
The submitted `result.json` is `reports/krajan-trend-pullback/result.json`
from that run (engine commit `a0e400c`): 36 orders, 12 positions
(11 closed, 1 open), win rate 90.9% (10W/1L), USDT total PnL
+10,222.94 (+1.02%), fees 2,335.66 USDT, max drawdown 2,416.26 USDT
(0.24%). Synthetic data — these figures evidence that the document runs
and trades as designed, not live-market performance.

AI tools were used to prepare this entry, as the hackathon allows; the
document was validated and backtested with the engine before submission.

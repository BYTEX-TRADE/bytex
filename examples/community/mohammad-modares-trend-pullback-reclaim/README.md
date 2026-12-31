# Trend pullback reclaim

Long-only BTC/USDT strategy for 1-minute bars, written as a Bytex version 2
strategy document (`strategy.json`, no C#).

## Idea

Chasing a breakout means paying the most extended price of the move. This
strategy does the opposite trade inside an established uptrend: it waits for a
pullback to the fast EMA and buys only the reclaim, when buyers have shown up
again, while refusing entries that are already stretched or euphoric.

## Entry conditions (all must hold on a bar close)

- The close crosses above EMA20 (`cond.cross`, bar-close confirmed) — the reclaim.
- The close is above EMA50, and EMA50's 10-bar percent slope is positive —
  the slower trend is up and still rising.
- RSI(14) is between 45 and 68 — momentum has recovered, but the move is not
  euphoric.
- The close is less than 0.35% above EMA20 (`ind.distance`, percent) — the
  entry is not extended, so the stop distance stays honest.
- Risk governors allow entry: realised loss today is under 2% of balance
  (`risk.dailyLoss`), and at least 30 bars have passed since a losing trade
  closed (`risk.cooldown`).

## Exit and risk rules

- One position at a time (`onlyWhenFlat`), sized by risk: 0.75% of balance
  lost if the stop is hit, with position notional capped at 20% of balance.
- Stop: 0.5 ATR below the 20-bar range low (excluding the current bar).
- Target: 1.8R. After +1R the stop trails to breakeven.
- Time stop: 240 bars (4 hours on 1-minute bars) — a pullback trade that has
  not worked in 4 hours is closed instead of hoped on.

Parameters (`fastEma`, `slowEma`, `rsiFloor`, `rsiCap`, `maxExtensionPct`,
`riskPct`) are declared in the document and can be swept without editing the
graph.

## Reproduce

Engine commit: `0d9470cd9988c7e00a25ac668cf1ea1655908b67` (main, 30 Dec 2026).
Data: the engine's own deterministic sample catalog (SIM BTCUSDT 1-minute
bars), generated locally — no subscription, no API keys.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/mohammad-modares-trend-pullback-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/mohammad-modares-trend-pullback-reclaim/backtest.json --output ./reports
```

`backtest.json` starts with 100,000 USDT + 1 BTC on the SIM venue and points
`payload.documentPath` at the submitted `strategy.json`. The engine writes
`reports/<run-id>/result.json`; the submitted `result.json` is that file, and
rerunning the commands above reproduces its figures (fills, final account
value in USDT, maximum drawdown).

## Honest result discussion

The sample catalog is synthetic (a seeded random walk), not real market data,
so the backtest proves the document runs, validates and reproduces — it does
not prove an edge. On driftless synthetic data with taker fees, a trend
pullback system is expected to lose slowly to fees; the figures in
`result.json` should be read that way. A real evaluation needs archived
exchange bars over several market regimes, which the same config accepts by
pointing `catalogPath` at a real catalog.

## AI disclosure

This submission was prepared with AI assistance at the author's direction.

## Actual run (31 Dec 2026)

- `documents validate`: **valid (0 warnings)**.
- Backtest on the deterministic sample catalog (5,000 SIM BTCUSDT 1m bars,
  2025-01-01 to 2025-01-04): 135 orders, 45 closed positions, win rate
  37.8% (17 winners / 28 losers), USDT 100,000 -> 99,270.73
  (PnL -729.27, -0.73%), fees 1,792.97, max drawdown 862.52 (0.86%),
  profit factor 0.69. Full figures in `result.json`.
- As expected on driftless synthetic data, fees dominate; this proves the
  document validates, runs and reproduces, not an edge.

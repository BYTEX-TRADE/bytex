# Squeeze momentum guard

Long-only volatility-expansion strategy as a version 2 strategy document.
It only buys when several independent conditions agree, and every entry is
gated by loss-based risk controls. The idea is to trade fewer, better-filtered
breakouts instead of every band touch, and to make the cost of being wrong
small and predefined.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` in the submitted backtest
  (retarget the single instrument ref for a live venue symbol).
- Input: 1-minute last-price candles, evaluated on bar close.

## Entry conditions (all must hold)

1. Close crosses above the upper Bollinger band (period 30, k 2.5) —
   volatility expansion, not a drift through the band.
2. ADX(14) > 30 — a trend is actually present.
3. +DI > -DI — the trend points up.
4. RSI(14) between 60 and 75 — momentum is strong but not exhausted.
5. Cooldown gate: at least 480 bars since the last losing close.
6. Daily loss gate: today's realised loss is under 3,000 USDT.

## Position sizing and risk rules

- Risk-percent sizing: 0.25% of balance risked against the stop reference
  (Bollinger middle band), capped at 10% of balance notional.
- Only when flat; one position at a time (entry/manage phases).
- Stop: 0.5 ATR below the Bollinger middle band level.
- Target: 1.5R. Trail: stop moves to breakeven after 1R.
- Time stop: 240 bars. A trade that has not worked in four hours is closed.

## Reproduce the submitted result

Engine commit: `0cc833d` (BYTEX-TRADE/bytex). Data: the repository's seeded
synthetic sample catalog, 5,000 one-minute bars, generated locally — no
subscription or external data needed.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/marshalshding-ux-squeeze-momentum-guard/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/marshalshding-ux-squeeze-momentum-guard/backtest.json \
  --output ./reports
```

Validation result: `valid (0 warnings)`.

## Backtest result (submitted `result.json`)

Period 2025-01-01T00:01Z to 2025-01-04T11:20Z, starting balances
1,000,000 USDT + 10 BTC, simulated venue fees and partial fills as shipped.

| Figure | Value |
| --- | --- |
| Orders | 12 |
| Positions (closed / open) | 4 / 0 |
| Win rate | 50.0% (2 winners, 2 losers) |
| Ending USDT balance | 999,497.40 |
| Realised PnL | -502.60 USDT (-0.05%) |
| Commissions | 800.11 USDT |
| Max drawdown | 1,360.95 USDT (0.14%) |

Honest note: on this synthetic random-walk sample the strategy loses a small
amount and commissions exceed the gross edge — the sample has no real trend
structure for the ADX/DI filters to exploit. What the run does demonstrate is
the risk behaviour: only 4 trades in 5,000 bars, drawdown contained at
0.14%, and no position left open. I would not run this live on 1-minute bars
without testing on real venue data at a higher timeframe first, where the
fee-to-move ratio is less punishing. Parameters are exposed for sweeps
(band period/width, ADX and RSI gates, risk %, cooldown, daily loss limit).

AI disclosure: this strategy and README were prepared with AI assistance and
then validated and backtested locally with the commands above; every figure
quoted is from that actual run.

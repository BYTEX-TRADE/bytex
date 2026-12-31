# RSI divergence VWAP reclaim

Long-only exhaustion snapback as a version 2 strategy document (no C#). It buys
only when three independent things agree that a sell-off is running out of
sellers, instead of buying every oversold print:

1. **Bullish divergence** — price closes at a lower low than any close in the
   last `lookback` bars (default 60) while RSI(14) does *not* make a lower low
   (`cond.pattern.divergence`). Sellers pushed price to a new low with less
   momentum than last time.
2. **Still oversold** — RSI(14) below `rsiCap` (default 32), so the entry is a
   snapback candidate, not a chase after the move already happened.
3. **VWAP reclaim** — the close is back above the daily VWAP. Divergence alone
   fires all the way down a trend; requiring the reclaim means buyers have
   actually taken the session average back before any money is committed.

## Market and timeframe

- Instrument in the submitted config: `SIM/BTCUSDT` (the engine's simulated
  venue), 1-minute bars, last price. The document itself only names the
  instrument once, so retargeting is a one-line edit.
- Long only, one position at a time (`onlyWhenFlat`), repeat enabled.

## Entry, exit, sizing, risk

- Entry: market buy when all three conditions above are true on a bar close,
  gated by a 120-bar cooldown after a losing close and a daily-loss governor
  (stop for the UTC day after realising a 2% loss).
- Sizing: risk-percent — `riskPct` (default 0.25%) of the balance is risked
  against the distance to the daily VWAP (the reclaim level; losing it again
  invalidates the idea), capped at 5% of balance notional.
- Protection (`risk.exit`): stop 2.5 × ATR(14) below entry, target 2R,
  stop trailed to breakeven after +1R, time stop after 240 bars so a
  snapback that never comes does not sit open.

## Reproduce the reported run

Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Data is the
engine's own deterministic sample catalog (seeded synthetic bars, **not** real
market data), generated with:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/gadelz-rsi-divergence-vwap-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/gadelz-rsi-divergence-vwap-reclaim/backtest.json \
  --output ./reports
```

Validation: `valid (0 warnings)`. Starting balances 1,000,000 USDT + 10 BTC,
simulated venue fees/fills as configured by the engine defaults in
`backtest.json`. The submitted `result.json` is the engine output of exactly
this run; rerunning it reproduced every figure below (only the run
timestamps/elapsed time differ).

## Result — an honest negative on synthetic data

Period 2025-01-01T00:01Z → 2025-01-14T21:20Z, 20,000 one-minute bars:

| Figure | Value |
|---|---|
| Orders / positions | 63 / 21 (21 closed, 0 open) |
| Win rate | 38.1% (8 winners, 13 losers) |
| USDT start → end | 1,000,000.00 → 998,740.73 |
| PnL | −1,259.27 USDT (−0.13%) |
| Fees | 2,101.14 USDT |
| Max drawdown | 2,349.26 USDT (0.23%) |
| Profit factor | 0.63 |

The sample catalog is a seeded random walk, so there is no real exhaustion
edge in it to harvest and fees dominate: gross of fees the strategy is
roughly flat (+841.88 USDT before 2,101.14 USDT of fees). I am submitting it
as a documented, reproducible result rather than tuning parameters until the
synthetic series happens to turn green — that would be fitting the seed, not
testing the idea. The risk rules did what they are for: worst drawdown stayed
at 0.23% of the starting balance across 21 trades.

## AI use

Written and run with AI assistance, per the hackathon rules; every number
above is from the actual runs described.

# VWAP reclaim with trend gate

Community strategy for the Bytex Open-Source Trading Engine Hackathon
(JSON strategy document, Engine 1.0.1, commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`).

## Idea

A long-only pullback entry for trending markets. Instead of chasing a
breakout or buying a dip blindly, the strategy waits for price to dip
below the daily VWAP and then **reclaim** it — a sign that buyers are
stepping back in — and only takes that signal while the broader trend
is intact and not exhausted:

- **Trigger:** close crosses above the daily VWAP (`ind.vwap`) on a bar
  close.
- **Trend gate:** Supertrend (10, ×3) direction is up.
- **Trend strength band:** ADX(14) between 18 and 45 — a real trend
  exists, but it is not so stretched that a pullback entry is chasing.
- **Direction confirmation:** +DI above −DI.
- **Not overbought:** RSI(14) below 68.

## Market and timeframe

BTCUSDT, 1-minute bars (`SIM` in the submitted backtest; retarget the
instrument in `strategy.json` for a live venue). One position at a time
(`onlyWhenFlat`), long only.

## Risk rules

- Position size: **0.75% of balance risked** per trade
  (`riskPercent` sizing against the stop distance).
- Stop: Supertrend line minus 0.5 × ATR(14).
- Target: 2.2R.
- Trail: move stop to breakeven after +1R.
- Time stop: exit after 240 bars (4 hours on 1-minute bars) if neither
  stop nor target is hit.
- No averaging down, no re-entry while a position is open; after a
  close the strategy returns to the entry phase.

Parameters (`adxMin`, `adxMax`, `rsiCap`, `riskPct`, `stopAtr`) are
document parameters and can be swept/overridden without editing nodes.

## Reproduce the backtest

From the repository root, with the .NET 10 SDK installed:

```sh
# 1. Validate the document
dotnet run --project src/Bytex.Cli -c Release -- documents validate \
  --document examples/community/qinglongghw-vwap-reclaim/strategy.json

# 2. Generate the deterministic sample catalog (seed 7, 20,000 bars)
dotnet run --project examples/Bytex.Examples -c Release -- \
  write-sample-catalog ./catalog 20000

# 3. Run the backtest (100,000 USDT starting balance, SIM venue)
dotnet run --project src/Bytex.Cli -c Release -- backtest \
  --config examples/community/qinglongghw-vwap-reclaim/backtest.json \
  --output ./reports
```

The sample catalog is the engine's own generated random-walk data
(`TestData.RandomWalkBars`, seed 7, start price 50,000, from
2025-01-01T00:00Z, 1-minute BTCUSDT bars on SIM), so the run is fully
deterministic and needs no external data or API keys. Fees and fills
are the simulated venue defaults. The submitted `result.json` is the
engine's JSON result from exactly this configuration.

## Reported figures (check these in `result.json`)

Run on 2026-12-30 (Ubuntu 24.04.5 LTS x86_64, .NET SDK 10.0.405),
20,000 generated 1-minute bars, 2025-01-01T00:01Z to
2025-01-14T21:20Z, 100,000 USDT starting balance:

- Orders: 56 · Positions: 18 (18 closed, 0 open)
- Win rate: 50.0% (9 winners / 9 losers), avg duration 1h34m
- USDT: 100,000.00 → **102,262.70** (PnL **+2,262.70 USDT, +2.26%**)
- Fees paid: 3,595.92 USDT
- Max drawdown: 2,662.61 USDT (2.62%)
- Profit factor: 1.48 · Expectancy: +125.71 USDT per position
- `documents validate`: **valid (0 warnings)**

Note: the sample data is a synthetic random walk, so these figures
prove the strategy runs, sizes, stops and targets as described — they
are not a claim about live-market profitability.

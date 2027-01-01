# EMA reclaim pullback

A long-only pullback strategy for a trending market, written as an Engine
version 2 strategy document (`strategy.json`). No C# required.

## Idea

In an uptrend, shallow pullbacks that reclaim the fast EMA tend to resume
rather than reverse. The strategy waits for that reclaim instead of buying
the dip blindly, and refuses entries when momentum is already stretched.

## Market and timeframe

- Instrument: BTC/USDT (document ref `primary`, SIM market key; retarget by
  editing the one `marketKey`).
- Candles: 15-minute, last price, evaluated on bar close.

## Entry conditions (all must hold on the same bar close)

1. The close crosses **above** EMA(20) — the reclaim.
2. The close is above EMA(100) — the trend filter.
3. RSI(14) is above 40 — momentum has actually turned up.
4. RSI(14) is below 65 — the move is not already overextended.

## Exit and risk rules

- Position size: risk 1% of balance to the stop (`riskPercent` sizing).
- Stop: below the 20-bar range low, offset by a further 0.5 × ATR(14).
- Target: 2R.
- After +1R the stop trails to breakeven.
- Time stop: 48 bars (12 hours) if neither stop nor target is hit.
- One position at a time (`onlyWhenFlat`, entry/manage phases).

All thresholds are document parameters (`fastEma`, `slowEma`, `rsiFloor`,
`rsiCap`, `lookback`, `atrMult`, `riskPct`) so a sweep can vary them without
editing the graph.

## Reproduce

From the repository root, with the .NET 10 SDK installed:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/Chrisjg2hf-ema-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/Chrisjg2hf-ema-reclaim/backtest.json --output ./reports
```

`backtest.json` expects a local catalog at `./catalog` containing 15-minute
BTCUSDT bars (`bx-candle:v2/SIM/BTCUSDT/minute/15/last/provider`), a SIM cash
account starting with 100,000 USDT, and no parameter overrides.

Data used for the result below: synthetic 15-minute BTCUSDT, 20,000 bars,
2025-01-01 to 2025-07-28, seeded random walk with regime drift
(seed 20261222, generator in `gen_bars.py`, CSV sha256
`57239b81a0a4cbe97c67fb5d17321553430cfda415775235d58b1e6143628b42`),
imported with `catalog add-instrument` (see `instrument.json`) and
`catalog import-csv`. Engine commit `9a6856b11a0cf7aad80eb03e0866953200437563`,
.NET SDK 10.0.100, Ubuntu 24.04.5.

## Result

Validation: `documents validate` with the catalog returned
`"valid": true, "findings": []`.

Backtest (20,000 bars, 2.47s, 100,000 USDT start, 0.1% maker/taker):
837 orders, 255 positions, 518 fills, win rate 32.9%, final balance
**64,564.01 USDT (-35.44%)**, max drawdown 40.43%, total commissions
43,674.75 USDT. Rerunning reproduced every figure exactly.

This is a poor result and I am reporting it as-is: on synthetic
random-walk data the reclaim signal has no edge, and risk-percent sizing
produced ~0.86 BTC positions, so 0.1% fees on ~64k USDT notional across
518 fills consumed the account. The fee breakdown in the engine report
made that diagnosis immediate. Treat this submission as a worked example
of the document workflow and its risk controls, not as a profitable
strategy; on real data the position sizing and fee drag need revisiting
first.

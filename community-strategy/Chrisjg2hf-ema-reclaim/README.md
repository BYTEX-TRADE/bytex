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
account starting with 100,000 USDT, and no parameter overrides. Record the
catalog source, period and checksum here before submitting, together with
the Engine commit used.

## Result

TODO before submitting: run the backtest above, copy
`reports/<run-id>/result.json` next to this README as `result.json`, and
quote the checkable figures here (fills, final account value in USDT,
maximum drawdown). Rerun once to confirm the figures reproduce exactly.

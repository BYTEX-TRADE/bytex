# Squeeze release with money-flow confirmation

Community strategy submission for the Bytex Open-Source Trading Engine
Hackathon (Community strategy track). Long only, BTCUSDT, 1-minute bars,
Engine version 2 strategy document (`strategy.json`), no engine code changes.

## Idea

Volatility compresses before it expands. This strategy does nothing while the
market is merely quiet, and nothing while it is merely trending. It waits for
a measured compression — Bollinger Bands sitting inside a Keltner Channel —
and then only buys the release if money flow confirms that buyers, not just
price, are pushing.

## Rules

- **Squeeze (arming):** Bollinger Bands (20, 2.0σ) entirely inside the Keltner
  Channel (20, 1.5 × ATR(10)) — upper band below the Keltner upper, lower band
  above the Keltner lower — for **6 consecutive bars**. A latch then keeps the
  setup armed.
- **Disarm:** a close below the lower Bollinger band resets the latch; a
  squeeze that resolves downwards is not traded on the way back up without a
  fresh squeeze.
- **Entry:** the close crosses above the upper Bollinger band at bar close,
  **and** Money Flow Index (14) > 55, **and** the close is above the Keltner
  midline (EMA 20). One position at a time, only when flat.
- **Sizing:** 25% of free balance per entry.
- **Exits:** stop below the prior 30-bar range low (current bar excluded) less
  0.5 × ATR(14); target 2R; stop trails to breakeven after +1R; 240-bar time
  stop. After a losing close, no new entry for 60 bars.

Parameters are the conventional squeeze settings (BB 20/2, KC 20/1.5) plus a
round MFI floor; they were not grid-searched. The neighbourhood table below
shows what nearby values do in the reference simulator, including the worse
ones.

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | Engine v2 strategy document (20 nodes, 31 edges) |
| `backtest.json` | Engine backtest configuration (SIM venue, 100,000 USDT) |
| `result.json` | Engine backtest result for that configuration (see below) |
| `sim.py` | Independent plain-Python reference simulator of the same rules |
| `sim-result.json` | Output of `python3 sim.py` (deterministic, seed 20261227) |

## Reproduce with the Engine

From the repository root (engine commit `0cc833d` or later):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 30000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/lqa1029-squeeze-release-flow/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/lqa1029-squeeze-release-flow/backtest.json \
  --output ./reports
```

The sample catalog is the deterministic synthetic random-walk catalog shipped
with the examples project (seed 7, start price 50,000, 1-minute SIM BTCUSDT
bars). The Engine writes `reports/lqa1029-squeeze-release-flow/result.json`;
check fills, final account value and maximum drawdown there.

## Engine backtest result (measured 2026-12-27)

Run by the account owner on engine commit `0cc833d`, .NET SDK 10.0.405,
30,000-bar sample catalog, 100,000 USDT starting balance, period
2025-01-01 to 2025-01-21 (synthetic bars). `documents validate` (with and
without `--catalog ./catalog`): **valid, 0 warnings**.

| Metric | Engine result |
| --- | ---: |
| Orders / positions (closed) | 480 / 151 (151) |
| Win rate | 57.0% (86 winners, 65 losers) |
| Final balance | 108,666.88 USDT (+8.67%) |
| Realised PnL | +8,666.88 USDT |
| Fees paid | 7,804.95 USDT |
| Max drawdown | 910.27 USDT (0.89%) |
| Profit factor | 2.01 |
| Expectancy | 57.40 USDT per position |

These are Engine figures on synthetic sample data — the sample series trends
strongly upward, so they show the document executes and trades as designed,
not a live-market claim. Full output is committed as `result.json`.

## Reference-simulator evidence (not the Engine)

`sim.py` re-implements the rules above in plain Python — it is not the Engine
and its numbers are not Engine results. It exists so the logic can be checked
without a .NET toolchain: 30,000 synthetic 1-minute bars in 2,500-bar regime
blocks (quiet / trend-up / chop / trend-down / volatile), seed 20261227,
0.1% fee each side, entry at the signal-bar close, stop checked before target
inside a bar.

Base parameters: **66 trades, 37.9% win rate, +1.743% on 100,000 USDT,
profit factor 1.226, max drawdown 2,739 USDT**; exits 39 stop / 22 target /
5 time-stop. Neighbourhood (same data):

| Variant | Trades | Win % | PnL % | Profit factor | Max DD (USDT) |
| --- | ---: | ---: | ---: | ---: | ---: |
| base (band 20, squeeze 6, MFI 55) | 66 | 37.9 | +1.743 | 1.226 | 2,739 |
| band 15 | 108 | 49.1 | +13.046 | 2.115 | 4,077 |
| band 25 | 41 | 26.8 | −1.743 | 0.649 | 2,045 |
| squeeze 3 bars | 100 | 39.0 | +3.832 | 1.326 | 3,437 |
| squeeze 10 bars | 40 | 32.5 | +1.395 | 1.297 | 1,984 |
| MFI floor 50 | 72 | 37.5 | +1.743 | 1.196 | 3,166 |
| MFI floor 60 | 65 | 35.4 | +1.087 | 1.133 | 3,305 |

Synthetic regimes prove the rules execute end to end and show where the idea
is fragile (band period); they are not a claim about live BTCUSDT.

## AI disclosure

This strategy document, README and reference simulator were drafted with AI
assistance and checked node-by-node against the document catalog in
`src/Bytex.Documents/Catalog`. The simulator numbers above are real output of
`sim.py` as committed, and the Engine figures are from the account owner's
own validate/backtest run (`result.json` as committed).

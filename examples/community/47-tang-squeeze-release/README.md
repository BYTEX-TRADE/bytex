# Squeeze release with trend confirmation

Long-only BTC/USDT strategy document (Engine V2 JSON, no C#) for the
DoraHacks Bytex hackathon community-strategy track.

## Idea

Volatility expansion is only traded when the preceding compression and the
direction agree:

1. **Compression** — the Bollinger-band width (30 bars, k=2) must sit at
   least 0.75 standard deviations below its own 50-bar mean
   (`ind.zscore` of `ind.bbands:width` < -0.75).
2. **Release** — the 1-minute close crosses above the upper Bollinger band
   on a bar close (`cond.cross`, `confirm: barClose`).
3. **Direction filters** — close above VWAP, ADX(14) > 25 and ROC(10) > 0,
   so breakouts against the prevailing flow are skipped.
4. **Cooldown** — after a losing close the strategy waits 60 bars
   (`risk.cooldown`) before it may enter again.

This is not a parameter change of an example: none of the shipped example
documents (EMA cross, breakout retest, support bounce) uses a width
z-score compression gate, a VWAP filter, or a post-loss cooldown.

## Risk rules

- Market entry, only when flat.
- Position size: 0.25% of balance at risk to the stop
  (`riskPercent`), capped at 2% of free balance estimated notional.
- Stop: 1.8 × ATR(14) below entry. Target: 2R.
- Trail: stop moves to breakeven after +1R.
- Time stop: 240 bars.

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`
(Engine 1.0.1), .NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64.

Data is the repository's own synthetic catalog — no download, no account,
no redistribution issue. `write-sample-catalog` generates 20,000 seeded
(seed 7) 1-minute SIM/BTCUSDT random-walk bars starting
2025-01-01T00:01Z:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/47-tang-squeeze-release/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/47-tang-squeeze-release/backtest.json --output ./reports
```

Validator output: `valid (0 warnings)` (also valid with `--catalog`).

## Reported result (`result.json`)

Synthetic random-walk data has no exploitable edge, so this run is
evidence of correct, reproducible execution and of the risk controls —
not a profitability claim. Fees are charged by the simulator.

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z → 2025-01-14T21:20Z (20,000 bars) |
| Orders / positions | 126 / 42 (42 closed, 0 open) |
| Win rate | 35.7% (15 winners, 27 losers) |
| USDT start → end | 1,000,000.00 → 998,932.36 |
| PnL | -1,067.64 USDT (-0.11%), fees 1,679.95 USDT |
| Max drawdown | 1,258.97 USDT (0.13%) |
| BTC | 10.00 → 10.00 |

Starting balances in `backtest.json`: 1,000,000 USDT + 10 BTC, cash
account on the SIM venue, simulator default fee/fill model, no parameter
overrides (document defaults are the traded parameters).

AI use: yes — the document and this README were drafted with an AI
assistant and then validated and backtested locally with the commands
above; all figures come from that actual run.

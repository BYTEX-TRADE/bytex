# Risk-first trend with volatility-regime gate

DoraHacks **Community strategy** track entry by `sdwous`. Long-only JSON
strategy document (format v2) for SIM BTCUSDT 1-minute bars from the
engine's seeded synthetic catalog. No C# needed.

## The idea

Most community breakouts answer "when do I enter?". This one answers
"when am I *allowed* to enter, and how much can it cost me if I am wrong?"
first, and only then looks for a trigger:

1. **Volatility-regime gate** — ATR(14) must sit between 20 and 250 USDT.
   Below the floor the market is dead and fees eat the move; above the
   ceiling it is panicking and a 2×ATR stop is either huge or meaningless.
   A setup outside the band is skipped, not sized down.
2. **Trend trigger** — EMA(21) crosses above EMA(200) on a 1-minute close.
3. **Risk-first sizing** — `riskPercent` 0.5% of balance against a stop
   price wired into the order node (`close − 2×ATR`, computed by two
   `ind.math` nodes), with a hard `maxPercentOfBalance: 25` ceiling, so a
   near stop can never turn "risk half a percent" into "hold the whole
   account" (the exact failure mode the sizing ceiling exists for).
4. **Exits** — resting 2×ATR stop via `risk.exit`, trail to breakeven after
   +1R, or a close back below the trend EMA. One position at a time
   (`onlyWhenFlat`), phases keep entry logic off while managing.

## Parameters

| Parameter | Default | Meaning |
|---|---|---|
| `emaFast` / `emaTrend` | 21 / 200 | trigger and trend EMAs |
| `atrPeriod` | 14 | ATR lookback |
| `atrFloor` / `atrCeiling` | 20 / 250 USDT | volatility band that permits entry |
| `stopAtr` | 2 | stop distance in ATRs |
| `riskPct` | 0.5 | % of balance lost if the stop is hit |

## Reproduce

Data is the engine's own seeded synthetic walk (`RandomWalkBars`, seed 7,
start 50,000, 20,000 one-minute bars, 2025-01-01T00:01Z to
2025-01-14T21:20Z), so no external data or API keys are needed. The run
below was made on engine commit `a0e400c`.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/sdwous-risk-first-trend/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sdwous-risk-first-trend/backtest.json \
  --output ./reports
```

`documents validate` passes with 0 warnings. Starting balance
100,000 USDT, cash account, no leverage. Run it twice: orders, fills and
final balance match exactly (only the run timestamps in `result.json`
differ) — that replay check is part of the submission.

## Result (engine output, `result.json`)

- Orders: **10** · Positions: **4** (3 closed, 1 open at the end)
- Win rate: **33.3%** (1 winner, 2 losers)
- Ending USDT balance: **99,375.26** from 100,000.00, with 0.01 BTC still
  held; total P&L **+42.71 USDT (+0.04%)**, realised −273.45,
  unrealised +316.16, fees 199.37
- Max drawdown: **304.42 USDT (0.30%)** · Profit factor 0.27 ·
  Sharpe 0.61

## Honest expectations

This is a risk-envelope demonstration, not a profit claim. On this
synthetic walk the gate keeps trading rare (4 positions in 20,000 bars)
and drawdown small, but realised trades lose to fees and the headline
number leans on one open position. Past or synthetic performance does
not predict live results.

## License

Apache-2.0, same as the engine. Original work by the author; AI assistance
was used to draft and check the document, and the submitted result was run
by the author before submission.

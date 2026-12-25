# Range sweep and reclaim

Long-only liquidity-sweep reversal, written as a Bytex v2 JSON strategy document (no C#).

## Idea

In a range, price often dips just below a recent low, triggers stops resting there, and then
snaps back inside the range. This strategy buys that snap-back ("sweep and reclaim") and only
when the market is not trending, because a break of the range low in a downtrend is usually a
continuation rather than a trap.

On each closed 1-minute bar, all of these must hold:

1. **Sweep.** The bar's low is below the lowest low of the previous `lookback` (60) completed
   bars (`level.range` with `excludeCurrent: true`, so the current bar is not part of the range).
2. **Reclaim.** The bar closes back above that prior range low.
3. **Rejection candle.** The bar is a bullish pin bar or a bullish engulfing bar
   (`cond.pattern.pinBar` or `cond.pattern.engulfing`).
4. **Ranging regime.** ADX(14) is below `adxMax` (25).
5. **Risk gates.** The cooldown after a losing close has expired, and the day's realized loss is
   still under the daily loss limit.

Entry is a market buy, only when flat.

## Market and timeframe

- Instrument: `SIM/BTCUSDT` (the repository's synthetic sample catalog), 1-minute bars, last price.
- Long only, one position at a time. Entry scanning and position management are separate phases.

## Exit, sizing and risk rules

- **Stop:** the sweep bar's low, minus `stopBufferAtr` (0.25) x ATR(14). If price trades back
  below the sweep low, the reclaim failed.
- **Target:** the midpoint of the prior range (`range:mid`), the natural mean of the range.
- **Trail:** the stop moves to breakeven after +1R.
- **Time stop:** `timeStopBars` (180) bars.
- **Sizing:** `riskPercent`, 0.25% of balance per trade, capped at 10% of balance notional. The
  sizing stop reference is the sweep low.
- **Cooldown:** 30 bars after a losing close.
- **Daily loss limit:** no new entries once the UTC day's realized loss reaches 1% of balance.

Every threshold is a document parameter, so a sweep can change it without editing the graph.

## Submitted backtest

- Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8` (2026-12-22), .NET SDK 10.0.405, Debian GNU/Linux 13 x64.
- Data: the repository's synthetic sample catalog, generated with
  `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000`:
  20,000 one-minute SIM/BTCUSDT bars, 2025-01-01T00:01Z to 2025-01-14T21:20Z.
  SHA-256 of the bars segment: `360b9bab76d6ee772094f9de76ee802e5f94c6b0740561af6c1cfc764d760b93`.
  This is generated random-walk data, not market history. It shows the document runs and
  reproduces; it does not show an edge.
- Starting balances: 1,000,000 USDT + 10 BTC, cash account on SIM, engine default fees and fills.

| Figure | Value |
| --- | --- |
| Orders / fills | 45 orders, 107 fills |
| Positions | 15 (15 closed, 0 open), all long |
| Win rate | 40.0% (6 winners, 9 losers) |
| USDT start -> end | 1,000,000.00 -> 998,212.13359479 |
| PnL | -1,787.86640521 USDT (-0.18%) |
| Fees | 2,999.33546342 USDT |
| Max drawdown | 2,087.0180341 USDT (0.21%) |
| Profit factor | 0.12 |
| Average duration | 11 min 20 s |

Honest read: realized PnL before fees is about +1,211 USDT (fees 2,999 minus the 1,788 net loss),
but commissions turn the run negative. The winners are small (average +39.32 USDT) because the
target is the range midpoint, while losers average -224.86 USDT. On this synthetic series the
reward-to-risk of the midpoint target does not pay for the stop distance plus fees. A real
evaluation needs archived venue data, and probably a wider target or a tighter stop.

A second run on the same commit and catalog produced a `result.json` identical to the submitted
one except for the wall-clock fields (`runStarted`, `runFinished`, `elapsedSeconds`).

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/rohitsurawat1-range-sweep-reclaim/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/rohitsurawat1-range-sweep-reclaim/backtest.json \
  --output ./reports
```

`backtest.json` uses paths relative to the repository root (`./catalog` and
`./examples/community/rohitsurawat1-range-sweep-reclaim/strategy.json`). The run writes
`reports/rohitsurawat1-range-sweep-reclaim/result.json`.

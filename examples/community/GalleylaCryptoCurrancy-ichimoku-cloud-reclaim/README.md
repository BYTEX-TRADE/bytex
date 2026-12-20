# Ichimoku cloud reclaim

A long-only trend-reclaim strategy document (version 2 format) for
`SIM/BTCUSDT` 1-minute bars. It buys only the bar close that reclaims the top
of the Ichimoku cloud when the rest of the Ichimoku picture already agrees,
instead of buying every cloud touch.

## Idea

A close through the cloud top is a weak signal on its own: price chops across
the cloud edge repeatedly in a range. This entry requires four conditions on
the same bar close:

1. **Reclaim** — close crosses above `cloudTop` (judged at bar close).
2. **TK alignment** — conversion line (9) is already above the base line (26).
3. **Future cloud bullish** — Span A ahead is above Span B ahead, so the cloud
   price is entering is a bullish cloud, not a bearish one.
4. **Not stretched** — RSI(14) below 72, so the reclaim is not bought at a
   local exhaustion print.

A 120-bar cooldown after any position close stops immediate re-entry churn
when price keeps crossing the cloud edge after an exit.

## Entry, exit, sizing

- Entry: market buy, fixed 0.05 BTC, only when flat.
- Stop: below the cloud bottom, offset by 0.5 × ATR(14) — the cloud that was
  reclaimed is the invalidation level.
- Target: 2R. Trail to breakeven after 1R. Time stop after 240 bars.
- Parameters (`conversion`, `base`, `spanB`, `rsiCap`, `atrMult`) are exposed
  in `strategy.json` for sweeps; defaults are the classic 9/26/52.

## Reproduce

Engine commit: `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`.
Data: the engine's synthetic sample catalog, generated deterministically by
the examples project (seeded random walk, 5,000 one-minute bars):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/GalleylaCryptoCurrancy-ichimoku-cloud-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/GalleylaCryptoCurrancy-ichimoku-cloud-reclaim/backtest.json \
  --output ./reports
```

`backtest.json` starts the SIM cash account at 1,000,000 USDT + 10 BTC and
uses the engine's default bar execution, fee and fill assumptions.
`result.json` in this directory is the unmodified engine output of that run;
rerunning the commands above reproduces the same orders, positions and
currency summary.

## Reported figures (checkable in `result.json`)

Synthetic random-walk data has no trend premium to harvest, so the honest
expectation is a small loss after fees — the point of the submission is the
entry logic and its risk wiring, not a tuned profit claim.

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z → 2025-01-04T11:20Z (5,000 bars) |
| Orders / positions | 63 / 21 (21 closed, 0 open) |
| Win rate | 33.3% (7 winners, 14 losers) |
| USDT ending balance | 999,915.15354 (start 1,000,000) |
| Realized PnL | −84.84646 USDT |
| Commissions | 111.65546 USDT |
| Max drawdown | 113.4651265 USDT (0.01%) |
| Profit factor | 0.43 |

Currency is USDT throughout; position size is in BTC.

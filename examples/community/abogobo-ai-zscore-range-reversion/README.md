# Z-score range reversion

A long-only mean-reversion strategy document for BTCUSDT one-minute bars. It
buys a statistically stretched dip only while the market is ranging, and only
after the stretch has started to heal — it does not catch the falling bar,
and it stands aside when a strong trend is running.

## Idea

Three things must line up on the entry bar:

1. **A stretch happened.** The close's z-score over 200 bars (`ind.zscore`)
   dipped below −2 at some point. That event is latched (`flow.latch`),
   because the reclaim bar itself is rarely still stretched. The latch is
   forgotten once the z-score recovers past 0 without an entry, so a stale
   stretch cannot trigger a late buy, and it resets when the entry phase is
   re-entered.
2. **The stretch is healing.** The z-score is back above −0.5, so price has
   already reverted most of the way toward its rolling mean before capital
   is committed.
3. **No strong trend.** ADX(14) is below 25. Mean reversion against a strong
   downtrend is how dip-buyers get run over; the ADX cap keeps the strategy
   in the ranging regime it was designed for.

## Exit and risk

- Fixed size 0.25 BTC, market order, only when flat.
- Stop 3× ATR(14) below entry, target 2R (`risk.exit`). The wide stop is
  deliberate: on one-minute bars a tight stop is mostly fee-generating noise.
- Trail to breakeven after +1R.
- Time stop after 180 bars, so a reversion that never completes does not
  sit open.

All thresholds are document parameters (`zPeriod`, `zStretch`, `zReclaim`,
`adxPeriod`, `adxCap`, `atrMult`, `size`) and can be swept without editing
the graph. The defaults above were picked from a small sweep on the sample
catalog below; tighter settings (shorter lookback, earlier reclaim, tighter
stop) traded far more often and lost to fees on the same data.

## Reproduce the reported run

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
Data: the repository's own seeded synthetic sample catalog — 20,000
one-minute BTCUSDT bars from the deterministic random walk in
`examples/Bytex.Examples/TestData.cs` (seed 7, start price 50,000), written
by the shipped example command. No external or redistributed market data is
used, so anyone can regenerate byte-identical input. Starting balances
1,000,000 USDT + 10 BTC on the SIM cash venue; the sample instrument charges
0.1% maker/taker fees. No parameter overrides and no extra seed: the
document defaults are what ran.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/abogobo-ai-zscore-range-reversion/catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/abogobo-ai-zscore-range-reversion/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/abogobo-ai-zscore-range-reversion/backtest.json --output examples/community/abogobo-ai-zscore-range-reversion/reports
```

## Reported figures (checkable in `result.json`)

| Figure | Value |
| --- | --- |
| Period | 2025-01-01 00:01 UTC → 2025-01-14 21:20 UTC (20,000 bars) |
| Orders / positions | 73 orders, 23 positions, all closed |
| Win rate | 47.8% (11 winners, 12 losers) |
| Ending balance | 1,000,435.56 USDT (start 1,000,000 USDT) |
| Realized PnL | +435.56 USDT after 761.18 USDT commissions |
| Max drawdown | 460.38 USDT (0.05%) |
| Profit factor | 1.47 |

Honest caveat: this is synthetic seeded data with a slight upward drift, so
the positive result shows the document runs end to end and survives its own
fees on this sample — it is not evidence of an edge on real markets. Fees
are the dominant cost (761.18 USDT paid to make 435.56 USDT), which is why
the defaults trade rarely: 23 positions in 20,000 bars.

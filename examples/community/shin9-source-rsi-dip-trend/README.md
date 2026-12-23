# RSI dip in an uptrend

A long-only dip-buying strategy document for BTCUSDT one-minute bars. It only
buys weakness inside a larger uptrend, and it waits for evidence the dip is
ending before entering instead of catching the falling bar.

## Idea

Three things must line up on the entry bar:

1. **A washout happened.** RSI(14) dipped below 28 at some point. That event is
   latched (`flow.latch`), because on one-minute bars RSI is almost never still
   oversold on the bar where price recovers. The latch is forgotten if RSI
   recovers past 55 without a reclaim, so a stale dip cannot trigger an entry
   much later, and it resets when the entry phase is re-entered.
2. **The trend is still up.** The close is above EMA(200), so the dip is a
   pullback inside an uptrend rather than a downtrend bounce.
3. **The dip is ending.** The close crosses back above EMA(20) on that bar
   (`cond.cross`, confirmed at bar close).

## Exit and risk

- Fixed size 0.25 BTC, market order, only when flat.
- Stop 2× ATR(14) below entry, target 2.5R (`risk.exit`).
- Trail to breakeven after +1R.
- Time stop after 240 bars, so a dip that never recovers does not sit open.

All thresholds are document parameters (`rsiPeriod`, `dipThreshold`, `fastEma`,
`slowEma`, `atrMult`, `size`) and can be swept without editing the graph.

## Reproduce the reported run

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
Data: the repository's own seeded synthetic sample catalog — 20,000 one-minute
BTCUSDT bars from the deterministic random walk in
`examples/Bytex.Examples/TestData.cs` (seed 7, start price 50,000), written by
the shipped example command. No external or redistributed market data is used,
so anyone can regenerate byte-identical input. Starting balances
1,000,000 USDT + 10 BTC on the SIM cash venue; the sample instrument charges
0.1% maker/taker fees.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/shin9-source-rsi-dip-trend/catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/shin9-source-rsi-dip-trend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/shin9-source-rsi-dip-trend/backtest.json --output examples/community/shin9-source-rsi-dip-trend/reports
```

## Reported figures (checkable in `result.json`)

| Figure | Value |
| --- | --- |
| Period | 2025-01-01 00:01 UTC → 2025-01-14 21:20 UTC (20,000 bars) |
| Orders / positions | 54 orders, 18 positions, all closed |
| Win rate | 44.4% (8 winners, 10 losers) |
| Ending balance | 1,000,140.71 USDT (start 1,000,000 USDT) |
| Realized PnL | +140.71 USDT after 618.55 USDT commissions |
| Max drawdown | 187.54 USDT (0.02%) |
| Profit factor | 1.22 |

Honest caveat: this is synthetic seeded data with a slight upward drift, so the
positive result shows the document runs end to end and survives its own fees on
this sample — it is not evidence of an edge on real markets. Fees are the
dominant cost (618.55 USDT paid to make 140.71 USDT), which is why the default
dip threshold is strict: looser settings trade far more often and lose to fees
on the same data.

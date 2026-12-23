# Quiet-band mean reversion

A long-only mean-reversion strategy document (JSON, schema 2.0) that buys a
washout only when the market is *quiet* — no strong trend to fight — and
refuses to keep catching the same falling market after a loss.

## Idea

Most lower-band buys fail for one of two reasons: the band is being walked
down by a real trend, or the trader re-enters immediately after being stopped
out. This strategy gates the classic Bollinger reclaim with both checks:

- **Reclaim, not touch.** Entry fires on the bar where the close crosses back
  *above* the lower Bollinger band (20, 2σ), so a close still pinned to the
  band does not trigger a buy.
- **Trend-strength veto.** ADX(14) must be below 25. In a strong trend a
  lower-band reclaim is usually a pause, not a bottom, so the strategy stands
  aside.
- **Washout confirmation.** CCI(20) must still be below −80 at the reclaim, so
  the entry is a recovery from an oversold reading, not a drift back inside
  the band.
- **Loss cooldown.** After a losing position closes, entries are blocked for
  30 bars (`risk.cooldown`), which breaks the stop-out → re-enter loop.

## Market and timeframe

Spot BTC/USDT (`bx-market:v2/SIM/BTCUSDT` in the shipped document; retarget
the one instrument ref to trade another symbol). The shipped candle series is
1-minute because that is what the reproducible sample catalog contains; the
parameters are in bars, so the same document runs unchanged on a higher
timeframe by changing the candle-series step. Mean reversion of this kind is
intended for ranging conditions — the ADX veto is what keeps it out of trends.

## Entry, exit, sizing, risk

- **Entry:** close crosses above the lower band AND ADX(14) < 25 AND
  CCI(20) < −80 AND cooldown clear. Market order, only when flat.
- **Sizing:** 5% of balance per position, hard-capped at 20% of balance
  (`maxPercentOfBalance`), so a parameter change cannot stake the account.
- **Stop:** 1.5 × ATR(14) below the fill price.
- **Target:** the Bollinger middle band at entry time (the mean the trade is
  reverting to), as a resting reduce-only order.
- **Time stop:** 120 bars. If the mean has not been reached by then, the
  premise is wrong and the position is closed.
- No trailing stop: the target is a fixed mean, and trailing would turn the
  trade into a different strategy.

All thresholds are document parameters (`bandPeriod`, `bandK`, `adxPeriod`,
`adxCap`, `cciCap`, `stopAtr`, `sizePct`) and can be swept without editing
the graph.

## Reproduce the run

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2` (the `Hackathon`
commit), .NET SDK 10.0.405, Ubuntu 24.04 x86_64.

The data is the engine's own deterministic sample catalog — no download and
no subscription: `write-sample-catalog` generates 5,000 one-minute
BTCUSDT bars from a seeded random walk (seed 7, start price 50,000, in
`examples/Bytex.Examples/TestData.cs`), so every machine produces the same
bars. Starting balances are 1,000,000 USDT and 10 BTC; the simulated venue
charges the sample instrument's 0.1% taker fee and executes on the bar OHLC
path (`barExecution: ohlcPath`).

From the repository root:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/piost-quiet-band-reversion/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/piost-quiet-band-reversion/backtest.json --output ./reports
```

Validation result: `Quiet-band mean reversion: valid (0 warnings)`.

## Reported figures (check these in `result.json`)

Run id `piost-quiet-band-reversion`, 5,000 bars,
2025-01-01T00:01Z → 2025-01-04T11:20Z:

| Figure | Value |
| --- | --- |
| Orders | 140 |
| Positions (closed / open) | 43 (43 / 0) |
| Winners / losers | 2 / 41 |
| USDT start → end | 1,000,000.00 → 996,309.76 |
| USDT PnL | −3,690.24 (−0.37%) |
| Commissions paid | 4,291.94 USDT |
| Max drawdown | 3,797.93 USDT (0.38%) |

Read the loss honestly: on one-minute synthetic noise with a 0.1% taker fee
each way, commissions (4,291.94 USDT) exceed the total loss — the gross
result before fees is positive but far too small to pay for 43 round trips.
This run is evidence that the document validates, trades, sizes, stops,
targets and cools down as described on data anyone can regenerate; it is not
evidence of an edge, and the parameters were not tuned against this seed.
Anyone evaluating it for real should use a higher timeframe and real market
data, where the fee-to-move ratio is not the whole story.

## AI disclosure

This strategy document and README were drafted with AI assistance and then
actually validated and backtested by the submitter on the commit above; the
figures are the engine's own output from that run.

# Quiet-band snapback

A long-only mean-reversion strategy document that refuses to fade a move while
the market is trending. It waits for a quiet regime, an oversold stretch below
the lower Bollinger band, and then buys the first bar that closes back inside
the band — the snapback — instead of catching the fall itself.

- **Market / input:** `bx-market:v2/SIM/BTCUSDT`, 1-minute bars
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`), evaluated on bar close.
- **Format:** Engine version 2 strategy document (`strategy.json`), no C# and
  no plugins required.

## Entry — all four conditions on the same bar

1. **Snapback:** the close crosses back above the lower Bollinger band
   (50 bars, 2.5 standard deviations) after stretching below it
   (`cond.cross`, confirmed at bar close).
2. **Quiet regime:** ADX(14) is below 25, so no strong trend is running
   against the fade. This is the condition that separates this entry from a
   plain band touch: in a strong downtrend the same stretch is a continuation
   signal, not a reversion signal, and the strategy stays out.
3. **Still oversold:** RSI(14) is below 40, so the snapback is bought while
   momentum is still washed out rather than after it has already recovered.
4. **Cooldown clear:** at least 30 bars have passed since the last losing
   position closed (`risk.cooldown`), which stops the strategy from
   immediately re-fading the same leg that just hurt it.

Entries are market buys, one position at a time (`onlyWhenFlat`), and the
entry conditions are only active in the `entry` phase; filling moves the
document to the `manage` phase until the position closes.

## Exit and risk rules

- **Stop:** 3 × ATR(14) below the entry price, fixed at entry
  (`risk.exit`, anchor `entry`). The stop is deliberately not anchored to the
  moving lower band: a band-anchored stop walks away from price as the band
  falls, which turns a defined risk into an open-ended one.
- **Target:** 2R, where R is the entry-to-stop distance.
- **Trail:** once the position is 1R in profit the stop moves to breakeven.
- **Time stop:** the position is closed after 240 bars (4 hours of 1-minute
  bars) if neither stop nor target has been reached — a snapback that has not
  snapped back in four hours is not the trade that was entered.
- **Sizing:** `riskPercent` 0.5% with a hard ceiling of 10% of the free
  balance (`maxPercentOfBalance`). The ceiling is the operative cap here: a
  snapback entry sits close to its lower-band reference level, so an uncapped
  risk-percent rule would size far larger than intended. In the reported run
  every position was capped at roughly 100,000 USDT notional on the
  1,000,000 USDT starting balance.

## Why these parameters

- 50 bars / 2.5σ: on 1-minute bars a 20-bar, 2σ band is crossed constantly and
  the distance back to the mean is smaller than the round-trip fee at the
  sample instrument's 0.1% taker rate. The wider, slower band makes the
  stretch rarer and the reversion distance worth paying fees for.
- ADX 25 is the conventional boundary between a ranging and a trending
  market; RSI 40 (not the textbook 30) because the entry bar has already
  closed back inside the band, by which point RSI has usually lifted off its
  low.
- A 3-ATR stop with a 2R target keeps the stop outside ordinary 1-minute
  noise while still defining R tightly enough for the breakeven trail at 1R
  to matter.

## Reproduce the reported run

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
.NET SDK used: 10.0.405 (Ubuntu 24.04.5 LTS).

The data is the repository's own seeded synthetic catalog — generated, not
archived market data — so any reviewer gets byte-identical bars with no
subscription and no redistribution question. The generator is
`TestData.RandomWalkBars` in `examples/Bytex.Examples`: seed 7, start price
50,000, 10,000 one-minute bars from 2025-01-01T00:01:00Z. Note that this
random walk has a slight upward drift by construction, which flatters any
long-only strategy; the figures below are reproducibility evidence for the
document, not a profitability claim.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/irmhds-quiet-band-snapback/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/irmhds-quiet-band-snapback/backtest.json \
  --output ./reports
```

`backtest.json` fixes the rest of the run: SIM venue, cash account, starting
balances 1,000,000 USDT and 10 BTC, the sample instrument's fee schedule
(0.1% maker / 0.1% taker), simulated fills bounded by the size on offer with
partial fills (`simulation: ["bookDepth", "partialFills"]` in the result),
and no parameter overrides — the document's own parameter values are what
ran. The engine writes `reports/irmhds-quiet-band-snapback/result.json`;
`result.json` in this directory is that file from the run reported here.

## Reported figures (check these in `result.json`)

Currency is USDT unless stated; the BTC balance starts and ends at 10 BTC
with no BTC-denominated PnL.

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01:00Z → 2025-01-07T22:40:00Z (10,000 bars) |
| Orders / fills | 49 / 98 |
| Positions | 14 closed, 0 open (10 winners, 4 losers, win rate 71.4%) |
| Ending USDT balance | 1,003,545.48 (start 1,000,000.00) |
| Realised PnL | +3,545.48 USDT (+0.35%) |
| Commissions paid | 2,808.33 USDT |
| Maximum drawdown | 1,743.09 USDT (0.17%) |
| Profit factor | 2.59 |
| Average position duration | 2 h 53 m |

The run was repeated three times on the same catalog; all three
`result.json` files are identical apart from the run timestamps and elapsed
time, as the determinism rule requires. Validation reports
`Quiet-band snapback: valid (0 warnings)`, with and without `--catalog`.

## Risks and limits

- Mean reversion loses when the regime filter is wrong: ADX lags, so the
  first leg of a new downtrend can still read as "quiet" and get faded. The
  3-ATR stop, the time stop and the post-loss cooldown bound that loss; they
  do not prevent it.
- The sample is 14 positions on synthetic, upward-drifting data. That is far
  too small — and too kind — to conclude anything about live performance.
  Fees already consume most of the gross edge (2,808 USDT of commissions
  against 3,545 USDT net), so a venue with worse fees or slippage can erase
  it entirely.
- Long-only, spot, one instrument. Nothing here has been run against live
  prices, and this is not investment advice.

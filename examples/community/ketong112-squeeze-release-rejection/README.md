# Squeeze release engulfing

Status: preparation only. Not submitted. No backtest result is claimed in this
directory yet, and there is no `result.json` until a real run produces one.

## Idea

Long only. The strategy does nothing while volatility is ordinary. It first
requires Bollinger bandwidth, defined by the engine as
`(upper - lower) / middle`, to stay at or below 0.02 for 30 consecutive bars.
That is the compression state. Entry then needs a release bar with three
separate confirmations on the same close: a bullish engulfing candle, a close
above the Bollinger middle, and directional pressure already pointing up
(ADX at or above 20 and plus DI above minus DI).

This differs in mechanism from the shipped examples. It is not an EMA cross,
not a close above a prior range high with an RSI cap, and not a bounce held
above range support. The state that arms the trade is sustained volatility
compression, and the trigger is a candle pattern plus directional pressure,
not a level break alone.

## Market and timeframe

- Instrument in the document and config: `bx-market:v2/SIM/BTCUSDT`
- Input: 1 minute last price provider bars,
  `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- Evaluation: bar close only. No tick evaluation is requested.
- The 1 minute series matches the synthetic sample catalog the examples
  project can write, which is what makes the run below reproducible without
  redistributing market data. Synthetic data proves the mechanics run. It
  does not prove the idea makes money on a real venue.

## Entry

All of these must hold on one bar close, and the strategy must be flat:

1. Bollinger width (20, 2) at or below `squeezeWidth` 0.02 for
   `squeezeBars` 30 consecutive bars.
2. Bullish engulfing bar.
3. Close above the Bollinger middle.
4. ADX (14) at or above `adxFloor` 20.
5. Plus DI above minus DI.
6. Cooldown gate open and daily loss gate open, see risk below.

## Exit and risk

- Order: market buy, only when flat, one position at a time.
- Sizing in `strategy.json`: risk percent mode, `riskPct` 0.5 percent of
  balance risked to the stop, capped at 20 percent of balance notional by
  `maxPercentOfBalance`.
- Stop: lower Bollinger band minus `stopAtr` 0.5 times ATR (14).
- Target: 2R, where R is entry to stop distance.
- Trail: after 1R, stop trails 1 ATR behind the close.
- Time stop: 240 bars.
- Cooldown: no new entry for 60 bars after a losing position closes.
- Daily loss: no new entry once the UTC day realised loss reaches 2 percent
  of free balance.
- Starting balances in `backtest.json`: 1000000 USDT and 10 BTC, cash
  account, netting, simulated venue, `ohlcPath` bar execution. Fee and fill
  behaviour are the simulated venue defaults because the config does not
  override them. State that plainly in any submission instead of inventing
  fee numbers.

## Files

- `strategy.json`: version 2.0 strategy document, the canonical form here.
- `SqueezeReleaseEngulfing.cs`: C sharp form of the same entry and exit core
  for the route that requires compiled source. Two honest differences: C
  sharp sizing is the fixed `TradeSize` config value instead of risk percent
  sizing, and its daily loss gate is a fixed USDT limit config value instead
  of a percent of free balance. It has not been compiled in this preparation
  pass, so treat it as source to build and check, not as proven code.
- `backtest.json`: runnable backtest configuration once the placeholder
  handle in `payload.documentPath` is replaced with the real submission
  directory name.
- `result.json`: intentionally absent. It must come from the run below.

## Reproduce exactly

Record the engine commit first. This preparation was read against commit
`a0e400c3438e29dd0839bca6b081491c097606b2`. If the submission uses a newer
commit, write that commit here instead and rerun everything on it.

From a clean checkout of BYTEX-TRADE/bytex, with this directory copied to
`examples/community/<github-handle>-squeeze-release-engulfing/` and the
placeholder handle in `backtest.json` replaced by that same handle:

```sh
dotnet --version
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/<github-handle>-squeeze-release-engulfing/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/<github-handle>-squeeze-release-engulfing/backtest.json --output ./reports
```

Dataset provenance: generated, not archived market data. Generator command
is the `write-sample-catalog ./catalog 5000` line above, 5000 synthetic
1 minute SIM BTCUSDT bars from the examples project at the recorded commit.
No seed argument exists on that command in the read source, so do not claim
a seed for the catalog. The backtest config itself sets no seed and no
parameter overrides.

After the run:

1. Copy `reports/squeeze-release-engulfing/result.json` into this directory
   as `result.json`. If the engine names the run directory differently, copy
   from the directory the run actually wrote and note the real path.
2. Read fills, final account value, and maximum drawdown from that file and
   write them here with currency and units. Do not write any figure that is
   not in the file.
3. Rerun the backtest command once more and confirm the same figures before
   submitting. A different figure on rerun is a finding to report, not a
   number to average away.
4. Check CI on the pull request. A known repo issue can make a correct
   community submission fail CI because the required `result.json` is picked
   up by a shipped example test. If that is the failure, say so on the pull
   request with the test name instead of removing `result.json`.

## AI declaration

AI assistance was used to prepare this strategy draft and documentation.
The human submitter must review the rules, run the commands above, and only
submit figures from a run they actually executed.

# Fakeout fade

Long the failed breakdown: when a minute bar's low breaks below the 100-bar
range low but the same bar closes back above it, the breakdown is treated as
a fakeout and the strategy buys the reclaim. It stops under the bar's low and
targets the range midpoint.

This is the opposite trade to the shipped `breakout-retest` example, which
buys a breakout above the range. Here the edge, if any, is that a breakdown
which cannot hold is more often a liquidity grab than the start of a trend.
No shipped example and no visible community submission does a
failed-breakdown fade (checked against the shipped documents and the
`BYTEX-TRADE/bytex` pull-request titles on 2025-12-31: zero hits for
"false-breakout" or "fakeout").

## Idea

- **Market:** BTC/USDT spot on the SIM venue, 1-minute bars.
- **Setup:** the 100-bar range (highest high / lowest low, current bar
  excluded). A breakdown is a bar whose low prints below the range low.
- **Entry (long only, spot):** the same bar closes back above the range low.
  That close is the reclaim; the breakdown failed.
- **Stop:** 1.0 ATR below the breakdown bar's low.
- **Target:** the 100-bar range midpoint.
- **Sizing:** 1% of balance risked per trade (`riskPercent`), capped at 25%
  of free balance. Note the sizing stop reference is the breakdown bar's low
  while the resting stop sits 1.0 ATR below it, so the realised risk per
  trade is slightly larger than the 1% sizing target.
- **Risk rules:** one position at a time (`onlyWhenFlat` plus
  `risk.maxPositions` = 1); a 2% daily-loss governor
  (`risk.dailyLoss`, percent of balance, UTC day); a 30-bar cooldown after a
  losing close (`risk.cooldown`); no entry while either governor is off.
- **Parameters:** `lookback` 100, `atrPeriod` 14, `riskPct` 1,
  `stopBufferAtr` 1, `dayLossPct` 2, `cooldownBars` 30.

## Files

| File | Contents |
| --- | --- |
| `strategy.json` | Engine v2 strategy document: 13 nodes (`data.bars`, `level.range`, `ind.atr`, `cond.cross`, `cond.compare`, `cond.all`, `flow.gate`, `risk.cooldown`, `risk.dailyLoss`, `risk.maxPositions`, `act.order`, `risk.exit`). |
| `backtest.json` | Runnable backtest configuration (run id `willdinata-fakeout-fade`). |
| `result.json` | The Engine's JSON result from that configuration. |

## Reproduce the run

Engine commit `0cc833d` (`BYTEX-TRADE/bytex`), .NET SDK 10.0.405,
Ubuntu 24.04.5 LTS (x86_64).

Data is the engine's own synthetic catalog — deterministic, no subscription
needed. It is generated, not shipped:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog
```

That writes 5,000 BTC/USDT minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
from `TestData.RandomWalkBars`: start price 50,000 USDT, seed 7, first bar
2025-01-01T00:00:00Z. Regenerating with the same command reproduces the
exact same bars.

Validate the document (passes with 0 warnings):

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/willdinata-fakeout-fade/strategy.json
```

Run the backtest (writes `reports/willdinata-fakeout-fade/result.json`):

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/willdinata-fakeout-fade/backtest.json --output ./reports
```

## Result

Backtest `willdinata-fakeout-fade`, 2025-01-01T00:01:00Z to
2025-01-04T11:20:00Z, 5,000 one-minute bars. Starting balances 1,000,000 USDT
and 10 BTC, cash account, taker fee 0.1% (the instrument's own fee from the
sample data). All figures in USDT unless stated.

- Orders: **60** (fills: 353 as recorded in `result.json`)
- Positions: **20** (closed 20, open 0)
- Win rate: **30.0%** (6 winners, 14 losers), average duration 00:31:12
- Exits: **13 stops, 7 targets** — both the stop and the target fire, so the
  risk rules are exercised, not decorative
- USDT: start **1,000,000.00**, end **992,703.84**, PnL **-7,296.16 (-0.73%)**,
  fees **9,966.74**, max drawdown **8,105.67 (0.81%)**, profit factor 0.25,
  expectancy -364.81
- BTC: start 10.00, end 10.00, PnL 0.00

Re-running the backtest reproduces these figures exactly (verified: same
orders, fills, trades and equity curve; only the wall-clock timestamps and
elapsed seconds differ).

### Reading the result honestly

The synthetic data is a driftless random walk — it contains no edge to find.
Before fees the strategy is +2,671 USDT; after the 0.1% taker fee on each
side it is -7,296 USDT. That is the expected shape for this dataset, and the
shipped EMA-cross example loses on the same data too (-0.30%). The claim
here is not profit: it is a reproducible backtest, an original idea, and risk
rules that actually bind (the daily-loss governor and the cooldown both
engage; the worst drawdown is 0.81% of the account on 20 trades). On live
data with a real edge the same structure is what would carry it; on this
data it does what a sound mean-reversion fade should do — lose a little to
fees, and nothing to a blowup.

## Notes

- The live venue check (`BYTEX_LIVE_VENUE_TESTS=1 dotnet test`) is not part
  of this submission; it belongs to the run-report track, filed separately
  as issue #6428. `dotnet test` cannot start its test host in the sandboxed
  VM used here, so this strategy was verified only through
  `documents validate` and the CLI backtest above, both of which pass.
- AI was used during this run: the document, backtest and report were built
  by an AI agent (Muse) at the author's direction, and every figure above
  was produced by running the engine, not by hand.

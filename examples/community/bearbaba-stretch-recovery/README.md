# Stretch recovery — oversold mean reversion with regime and volatility gates

Long-only mean reversion for `SIM/BTCUSDT` on 1-minute bars, submitted as a
version 2 strategy document (`strategy.json`). It is not a parameter change of
a shipped example: the shipped documents follow an EMA cross, buy a range
breakout, or buy a hold above range support. This one buys statistical
exhaustion only after momentum has started to turn, and only in a market
regime where reversion is the right bet in the first place.

> **AI disclosure.** This submission was prepared with AI assistance (Muse)
> under the author's direction. The strategy idea, parameters, backtest and
> every figure below were produced and checked by running the Engine in this
> repository; no figure is estimated or copied from elsewhere. The work is
> original and is offered under the repository's Apache License 2.0.

> **No profit claim.** The reported run **lost money** after commissions
> (−981.03 USDT on 100,000 USDT, see below). This is a reproducible research
> artifact, not a recommendation and not evidence the strategy will make
> money on any market, real or simulated.

## The idea

Mean reversion fails in two predictable ways: buying a falling knife in a
strong downtrend, and paying round-trip fees for moves smaller than the fee.
The entry rules are built to refuse both:

1. **Stretched** — the z-score of the close against its 50-bar rolling mean
   is below −1.5: price is statistically far below where it has been trading,
   not merely down on the day.
2. **Washed out but turning** — RSI(14) is below 35 *and* the 3-bar slope of
   RSI is positive. Oversold alone is not a buy signal here; the oscillator
   must already be recovering, so the strategy does not catch the first leg
   down.
3. **Ranging regime** — ADX(14) is below 25. In a trending market a stretched
   price tends to stay stretched; reversion is only attempted when trend
   strength is low.
4. **Volatility gate** — ATR(14) is below 0.35% of price. Above that, bars
   are moving violently enough that a 1.5-ATR stop is a different trade than
   the one being sized.

All seven entry conditions (the four above, a 30-bar cooldown after a losing
close, and a one-position limit) must hold on the same bar close. The
document evaluates at bar close only; there is no tick evaluation and no
look-ahead — every indicator reads completed bars.

## Exit rules

A position leaves on whichever comes first:

- **Stop** — 1.5 × ATR(14) below the entry bar's close. The same computed
  level (`close − 1.5·ATR`, built with `ind.math` nodes) is fed to both the
  sizing node and `risk.exit`, so the stop that sizes the trade is the stop
  that protects it.
- **Target** — 1.5R, where R is the entry-to-stop distance.
- **Breakeven trail** — after +0.8R the stop moves to the entry price.
- **Normalisation exit** — `act.close` when the z-score rises above −0.2:
  the stretch that justified the trade no longer exists, so the thesis is
  done even if the R target was not reached.
- **Time stop** — 60 bars. A reversion that has not happened in an hour of
  1-minute bars is not the trade that was entered.

Entry and exit conditions live in separate document phases (`entry` /
`manage`), so entry conditions cannot fire while a position is open and the
normalisation exit cannot fire while flat.

## Position sizing and risk

- `riskPercent` sizing at **0.5% of balance** risked to the stop, with a hard
  ceiling of **20% of the free balance** in one position
  (`maxPercentOfBalance`), exactly the combination the document guide warns
  is needed when a stop is near.
- On this dataset the ceiling is what actually binds: a 1.5-ATR stop on
  1-minute bars is roughly 0.2% of price, so risking a full 0.5% would stake
  well over the whole balance. Positions therefore came out near 20,000 USDT
  notional (≈0.4 BTC early in the run), and a stop-out cost roughly
  85–90 USDT including both commissions — about 0.09% of the account, not
  0.5%. Anyone reusing this document on a slower timeframe should re-check
  which of the two numbers governs.
- One position at a time (`onlyWhenFlat`, `risk.maxPositions` = 1), long only,
  spot cash account, no leverage, no shorting.
- 30-bar cooldown after a losing close, so a sequence of failed reversions
  cannot re-enter on consecutive bars.

## Data and reproducibility

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.

The data is the repository's own seeded synthetic catalog, so a reviewer
needs no subscription and no redistribution rights are involved:

- Generator: `write-sample-catalog` in `examples/Bytex.Examples`, which calls
  `TestData.RandomWalkBars` with its built-in defaults — **seed 7**, start
  price **50,000 USDT**, first bar **2025-01-01T00:01:00Z**, 1-minute bars.
  The seed is fixed in the generator, not a command-line option.
- This run used **20,000 bars** (2025-01-01T00:01:00Z →
  2025-01-14T21:20:00Z), `bx-market:v2/SIM/BTCUSDT`,
  `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`.
- Starting balance **100,000 USDT**, no starting BTC, so the ending balance
  is the whole account value in one currency.
- Fees: the sample instrument's stored rates, **0.1% maker / 0.1% taker**
  (`TestData.BtcUsdt`); `backtest.json` sets no fee override.
- Fill assumptions, stated explicitly in `backtest.json`: `barExecution:
  ohlcPath`, `probFillOnLimit: 1`, `probSlippage: 0`, `fillModelSeed: 42`.
  Zero slippage is optimistic and is a limitation, below.
- No parameter overrides: the run uses the defaults declared in
  `strategy.json`.

This is synthetic data with a slight upward drift built into the generator
(the drift term is `(random − 0.48) · price · 0.002`), so the price path is
not a neutral stand-in for a real market. The run shows the document
executes, sizes, exits and accounts as described; it does not validate the
idea against real BTCUSDT history.

### Commands

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/bearbaba-stretch-recovery/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/bearbaba-stretch-recovery/backtest.json --output ./reports
```

The validator reports the document **valid with 0 warnings**, with and
without `--catalog`. The backtest writes `reports/bearbaba-stretch-recovery/`
(`result.json`, `summary.txt`, `fills.csv`, `positions.csv`, …); the
submitted `result.json` is that file, unedited. `./catalog` and `./reports`
are generated working directories and are not part of the submission.
Rerunning the same commands reproduced every figure below exactly
(iterations, orders, positions, per-currency results and trade statistics
identical; only wall-clock fields in `result.json` differ).

## Reported result (USDT unless stated)

| Figure | Value | Where to check |
| --- | ---: | --- |
| Bars / iterations | 20,000 | `result.json` → `iterations` |
| Orders | 94 | `result.json` → `totalOrders` |
| Fills | 60 (31 buys, 29 sells; includes partial fills) | `result.json` → `fills` (length) |
| Positions | 28, all closed, 0 open, all long | `result.json` → `trades` |
| Winners / losers | 10 / 18 (win rate 35.7%) | `result.json` → `trades` |
| Starting balance | 100,000.00 | `result.json` → `currencies[USDT]` |
| **Final account value** | **99,018.97** (99,018.96515563) | `endingBalance` |
| Realised PnL | −981.03 (−0.98%) | `realizedPnl`, `returnPercent` |
| Commissions paid | 1,114.80 | `totalCommissions` |
| **Maximum drawdown** | **981.03 (0.98%)** | `maxDrawdown`, `maxDrawdownPercent` |
| Average winner / loser | +16.28 / −63.54 | `trades.averageWinner/Loser` |
| Largest winner / loser | +29.03 / −89.65 | `trades.largestWinner/Loser` |
| Profit factor / expectancy | 0.14 / −35.04 per position | `profitFactor`, `expectancy` |
| Average holding time | 773.57 s (≈12.9 bars) | `trades.averageDurationSeconds` |

## What the run actually shows

The honest reading is that **fees, not signal direction, decided this run**.
Realised PnL plus commissions is +133.77 USDT, so before costs the entries
were roughly flat-to-slightly-positive on this path; 1,114.80 USDT of
commissions (≈39.81 USDT per position, the 0.1%-per-side rate on ≈20,000 USDT
notional) turned that into a 981.03 USDT loss. A 1-minute mean-reversion
trade whose stop is ≈0.2% of price cannot pay a 0.2% round-trip fee and
survive — that arithmetic, visible in one reproducible run, is the main
thing this submission demonstrates.

Two structural weaknesses are also visible and are not hidden:

- **Exit asymmetry.** The normalisation exit caps most winners early
  (average winner +16.28) while losers run to the stop (average loser
  −63.54). At a 35.7% win rate that payoff shape cannot break even; a wider
  z-exit or a target-first exit would change the shape, at the cost of
  holding a thesis that has already normalised.
- **The sizing ceiling binds** (see above), so the headline 0.5% risk number
  is not the risk actually taken on this timeframe.

Sensible next steps, in order: rerun on real archived BTCUSDT bars at a
slower timeframe (15-minute or 1-hour) where ATR moves are large relative to
fees; sweep `zEntry`/`zExit`/`atrMult` out-of-sample rather than on this
seed; and add a slippage assumption (`probSlippage > 0`) before believing
any of it. Parameters were chosen from the idea, not fitted to this seed,
and deliberately not retuned after seeing the loss.

## Known CI issue with `result.json`

`ShippedExampleTests.Every_shipped_example_loads_through_the_call_the_cli_makes`
scans every JSON file under `examples/` and decides how to read it by shape:
node config, search, batch, backtest (`venues`), reference (`expect`), and
anything else as a strategy document. A community `result.json` — which the
community instructions require — matches none of the named shapes, so it
falls through to `DocumentJson.Deserialize` and throws
`JsonException: The JSON property 'runId' could not be mapped to any .NET
member contained in type 'Bytex.Documents.Schema.StrategyDocument'`.
`strategy.json` and `backtest.json` in this directory load through their
intended branches; only the required result file trips the fallback. The fix
belongs in the test, not in the result file (editing the Engine's output to
look like a document would falsify the evidence): add a branch before the
fallback that recognises a backtest result (for example `runId` +
`currencies`) and deserialises it as `Bytex.Backtest.BacktestResult`. Until
that lands, this submission cannot be all-green in CI through no fault of
its own files.

## Files

| File | Contents |
| --- | --- |
| `strategy.json` | Version 2 strategy document: 24 nodes (z-score, RSI + slope, ADX, ATR, math-built stop level, gated entry, `risk.exit`, normalisation close), 10 declared parameters. |
| `backtest.json` | Runnable Engine configuration: SIM cash venue, 100,000 USDT, explicit fill assumptions, catalog and document paths relative to the repository root. |
| `result.json` | The Engine's JSON result from the run above, unedited (includes the full equity curve, which is why it is large). |
| `README.md` | This file. |

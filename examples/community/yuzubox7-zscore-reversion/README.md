# Z-score stretch reversion

A mean-reversion entry that needs no price level, no pattern and no hand-drawn
line: it measures how far the close has travelled from its own rolling mean, in
its own rolling standard deviations, and buys the stretches that are unusual for
that instrument.

Most level-based reversion strategies need a support level to exist first, and a
level that nobody can name is a level nobody can trade. A z-score asks a
different question - *is this bar unusual for this market over the last hour?* -
so it works on any instrument whose bars are in the catalog, with no per-symbol
configuration.

## The idea

- **Entry.** The close is below the mean by more than `zEntry` standard
  deviations of the last `zWindow` bars, the close is still above a slow EMA
  (`vetoPeriod`, 120 bars by default here), and the strategy is not cooling down
  after a losing trade.
- **Exit.** The close has come back to the mean (`zExit` = 0), or the protective
  exit took it off first: an ATR stop at `atrMult` × ATR(14) below the fill, a
  target of `targetR` × the risk, or a time stop after `timeStopBars` bars.
- **Sizing.** A fixed `size` in the base asset (0.25 BTC by default). The
  document prices risk in ATR, not in the account, so a fixed size keeps the
  example readable; swap the sizing block for `riskPercent` with
  `maxPercentOfBalance` to make it risk-based.
- **Risk rules.** One position at a time (`onlyWhenFlat`), the ATR stop and the
  target both live at the venue through `risk.exit`, and `risk.cooldown` blocks
  new entries for `cooldownBars` bars after a loss - the classic way a reversion
  strategy keeps buying into the same falling market.

The trend veto is the part that does the quiet work: without it the strategy
buys every stretch, including the ones at the start of a leg down. With it, only
stretches inside a market that is still above its 2-hour EMA are taken.

## The document

`strategy.json` is an engine strategy document (schema 2.0), so it runs in
backtest, sandbox and live from the same file. The graph is:

| Node | Type | Role |
| ---- | ---- | ---- |
| `bars` | `data.bars` | the primary minute series |
| `zs` | `ind.zscore` (period `zWindow`) | how unusual the close is |
| `veto` | `ind.ema` (period `vetoPeriod`) | slow trend filter |
| `stretched` | `cond.compare` (`a` < `zEntry`) | the stretch |
| `aboveVeto` | `cond.compare` (close > EMA) | the veto |
| `entryOk` | `cond.all` | stretch ∧ veto ∧ cooldown ok |
| `buy` | `act.order` (market, buy) | entry sized by `size` |
| `reverted` | `cond.compare` (`a` ≥ `zExit`) | the mean is back |
| `exit` | `act.close` | leave at the mean |
| `atr` | `ind.atr` (14) | stop distance |
| `protect` | `risk.exit` | ATR stop, `targetR` target, time stop |
| `cooldown` | `risk.cooldown` | no re-entry after a loss |

## Parameters

| Name | Default | Meaning |
| ---- | ------- | ------- |
| `zWindow` | 60 | bars in the rolling mean and deviation |
| `zEntry` | -1.5 | entry threshold in standard deviations |
| `zExit` | 0 | exit threshold (the mean) |
| `vetoPeriod` | 120 | slow EMA that has to be below price |
| `atrMult` | 2.5 | stop distance in ATR multiples |
| `targetR` | 1.5 | target in multiples of the risk |
| `timeStopBars` | 240 | take the position off after this many bars |
| `cooldownBars` | 30 | no entry for this many bars after a loss |
| `size` | 0.25 | fixed trade size in BTC |

## Reproduce the run

Engine: BYTEX `0.11.0` (source at commit `a0e400c3438e29dd0839bca6b081491c097606b2`,
the `main` this was written against). Run everything from the repository root.

1. Build and generate the sample catalog (deterministic: seed 7, 5000 one-minute
   bars from 2025-01-01T00:01:00Z, starting price 50 000):

   ```sh
   dotnet build
   dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
   ```

   `write-sample-catalog` writes `bx-market:v2/SIM/BTCUSDT` and 5000 bars of
   `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` into `./catalog`. It is the
   same generator the repository's quick start prints, with the default seed, so
   the bars are identical on every machine.

2. Check the document the way CI does:

   ```sh
   dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/yuzubox7-zscore-reversion/strategy.json
   ```

3. Run the backtest:

   ```sh
   dotnet run --project src/Bytex.Cli -- backtest --config examples/community/yuzubox7-zscore-reversion/backtest.json --output ./reports
   ```

   The run writes `reports/zscore-reversion-sample/`. `result.json` in this
   directory is that file, copied unchanged.

## What the run produced

Configuration: `SIM` cash account, `1 000 000 USDT` and `10 BTC` to start, maker
and taker 10 bp on the simulated spot instrument, `barExecution: ohlcPath`.

| Figure | Value |
| ------ | ----- |
| Bars processed | 5 000 (`2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z`) |
| Orders / positions | 36 orders, 9 closed positions, 0 open |
| Win rate | 55.6 % (5 winners, 4 losers) |
| Net P&L (USDT) | +1.24006 USDT, including 245.03494 USDT of commissions |
| Max drawdown | 64.9750925 USDT (0.0065 %) |
| Sharpe / Sortino | 0.545 / 0.815 |
| Profit factor | 1.0372 |

A reviewer can check any of them in `result.json`: `totalOrders` is 36,
`totalPositions` is 9, and the `currencies[0]` block carries the balances,
commission total, drawdown and ratios above. `runStarted`, `runFinished` and
`elapsedSeconds` differ on every run; every figure above is reproducible, because
the data is generated and the engine is deterministic.

Rerunning step 3 twice gives byte-identical `orders.csv`, `fills.csv` and
`positions.csv`. The small net result is the point worth reading: the bundled
catalog is a seeded random walk with no exploitable structure, so the strategy
pays 245 USDT in commission to earn back 246 - what the run demonstrates is that
the mechanism trades when it should and exits when it should, not that a random
walk can be predicted.

## Honest notes

- On the random walk the win rate is 55.6 % and the profit factor 1.04, which is
  what a short-horizon reversion rule should look like when the market has no
  memory: most trades end slightly green, and the fees are nearly the whole of
  the P&L. Run it on bars with real microstructure before reading anything into
  the sign of the result.
- The strategy is long-only. A short leg is one more `act.order` with `side:
  sell` and the mirrored comparisons, and was left out so the risk rules stay
  legible.
- `timeStopBars` is what keeps a position from sitting through a trend that never
  comes back; without it the ATR stop alone holds a losing position for as long
  as the trend lasts.

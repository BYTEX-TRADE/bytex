# ATR flush snapback

A long-only reversal that waits for two things in a row: a fall that is large
*for this market right now*, and a bar that takes back the whole of the bar
before it. The fall is measured in ATR multiples, not in percent, so the same
rule asks for a bigger drop when the market is noisy and a smaller one when it
is quiet. The confirmation is plain price action: the close of the current bar
is above the high of the previous one.

## The idea

- **Flush.** The close `lookback` bars ago minus the previous bar's close,
  divided by the current ATR(`atrPeriod`), is at least `flushAtr`. The
  previous close is used rather than the current one, so the fall is measured
  up to the bar before the snapback and is not shrunk by the snapback itself.
- **Snapback.** The current bar closes above the previous bar's high.
- **Entry.** Both of the above, the daily loss limit not reached, and no open
  position (`onlyWhenFlat`). A market buy at the close of the snapback bar.
- **Exit.** `risk.exit` places, at the venue, the moment the position opens:
  - a stop `stopAtr` ATR below the low of the snapback bar (the bar that
    triggered the entry);
  - a target `targetR` times the entry-to-stop distance above the entry;
  - a time stop after `timeStopBars` bars that closes whatever is left.
- **Sizing.** A fixed `size` in BTC (0.1 by default). Because the stop sits
  under a bar low, the risk per trade varies with that bar; swap the sizing
  block for `riskPercent` with `maxPercentOfBalance` to make it constant.
- **Risk rules.** `risk.dailyLoss` blocks new entries once the UTC day's
  realised loss on the instrument reaches `dailyLossPct` percent of the
  balance. One position at a time.

Market: `SIM/BTCUSDT` spot, one-minute bars, evaluated at the bar close.

## The document

| Node | Type | Role |
| ---- | ---- | ---- |
| `bars` | `data.bars` | the primary minute series |
| `atr` | `ind.atr` (`atrPeriod`) | the market's current noise |
| `prev` | `level.prevBar` (back 1) | previous bar's close and high |
| `start` | `level.prevBar` (back `lookback`) | the close the fall is measured from |
| `fall` | `ind.math` (subtract) | `start.close - prev.close` |
| `fallAtr` | `ind.math` (divide) | the fall in ATR multiples |
| `flushed` | `cond.compare` (>= `flushAtr`) | the fall is large enough |
| `reclaim` | `cond.compare` (close > `prev.high`) | the snapback bar |
| `dayOk` | `risk.dailyLoss` (% of balance) | daily loss limit not reached |
| `entry` | `cond.all` | flushed and snapback and day OK |
| `buy` | `act.order` (market buy, only when flat) | the entry |
| `protect` | `risk.exit` | stop under the bar low, R target, time stop |

## Parameters

| Name | Default | Unit | Meaning |
| ---- | ------- | ---- | ------- |
| `atrPeriod` | 14 | bars | ATR window |
| `lookback` | 10 | bars | how far back the fall is measured from |
| `flushAtr` | 2 | ATR multiples | minimum fall over the window |
| `stopAtr` | 0.5 | ATR multiples | stop distance below the snapback bar's low |
| `targetR` | 2 | R | target as a multiple of entry-to-stop distance |
| `timeStopBars` | 60 | bars | close the position after this many bars |
| `dailyLossPct` | 0.05 | % of balance | daily realised loss limit (UTC day) |
| `size` | 0.1 | BTC | fixed trade size |

## Reproduce

Engine commit `a0e400c` (main on 2026-12-15), .NET SDK 10.0.405. From the
repository root:

```sh
# 1. the sample catalog: SIM/BTCUSDT, 5000 one-minute random-walk bars, seed 7 (the generator's default)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. validate the document (same check as CI)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/zero-bots-atr-flush-snapback/strategy.json

# 3. run the backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/zero-bots-atr-flush-snapback/backtest.json --output ./reports
```

`backtest.json` uses the default parameters (no overrides): a cash account on
`SIM` with 1,000,000 USDT and 10 BTC, netting, `barExecution: ohlcPath`, and
the instrument's own fees (0.1 % maker and taker). The data window is the
whole catalog, 2025-01-01T00:01Z to 2025-01-04T11:20Z.

## Results

`result.json` is the engine's output of step 3 on BYTEX Engine 1.0.1 (commit 0cc833d), copied unchanged. Figures
to check (USDT unless stated):

| Figure | Value | Where in `result.json` |
| ------ | ----- | ---------------------- |
| Orders | 52 | `totalOrders` |
| Positions | 17, all closed | `totalPositions` |
| Fills | 34 | `fills` |
| Exits | 5 targets, 11 stops, 1 time stop | `orders` (limit / stop-market / market sells) |
| Win rate | 29.4 % (5 winners, 12 losers) | `positions` |
| Commissions | 178.76131 | `currencies[USDT].totalCommissions` |
| Net PnL | -169.56531 (-0.0170 %) | `currencies[USDT].totalPnl` |
| Ending balance | 999,830.43469 | `currencies[USDT].endingBalance` |
| Max drawdown | 183.296958 (0.0183 %) | `currencies[USDT].maxDrawdown` |
| Profit factor | 0.28 | `currencies[USDT].profitFactor` |

The BTC balance is unchanged at 10 BTC: every position is opened and closed
inside the run.

Running step 3 twice gives byte-identical `orders.csv`, `fills.csv`,
`positions.csv` and `equity_USDT.csv` (checked with SHA-256).

### Reading the result honestly

The sample is a seeded random walk, so there is no edge to find and the sign
of the result is not a claim about real markets. Before commissions the 17
trades made +9.20 USDT; the 0.1 % taker/maker fee on both legs turned that
into a loss. On a venue with lower fees, or on bars long enough for the
target to be large against the fee, that balance shifts; on this sample it
does not.

How the default `flushAtr` was chosen, one parameter at a time, same data:

| `flushAtr` | Positions | Win rate | Net PnL |
| ---------- | --------- | -------- | ------- |
| 2 (default) | 17 | 29.4 % | -169.57 |
| 2.5 | 5 | 60.0 % | -2.29 |
| 3 | 2 | 50.0 % | -17.41 |
| 4 | 0 | - | 0.00 |

A deeper flush trades far less; 2 is the default so that the run has enough
trades for a reviewer to check the mechanics (stop placement, target,
time stop) and not because it scored best.

## Risks

- **Catching a falling knife.** A flush can be the start of a trend, not the
  end of one. The stop under the snapback bar's low is what limits that, and
  it sits at the venue, so it fills inside the bar rather than at the next
  close.
- **Fees.** Targets are a couple of ATR on one-minute bars; at 0.1 % per leg
  that is close to the expected move. Use it on longer bars or cheaper fees.
- **Variable risk per trade.** Fixed size with a bar-low stop means a wide
  snapback bar risks more. See "Sizing" above for the risk-based variant.
- **Spot, long only.** It never shorts a rip; a mirror image would need a
  margin or perpetual account.

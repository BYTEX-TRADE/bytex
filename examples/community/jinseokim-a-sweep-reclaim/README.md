# Sweep Reclaim

Sweep Reclaim buys a long position after price dips below the last confirmed swing low and then closes back above it. It is a three-phase state machine: it scans for the sweep, arms for a few bars while it waits for the reclaim, and then manages the open trade. The sweep depth is measured in ATR units, so the same parameters work at any price level. The trend filter is inverted. The strategy trades only when a linear regression fits the recent closes poorly, which means the market is ranging. Half the position is closed when the close crosses the opposite swing high. Author: Kim Jinseo (@jinseokim-a).

## How it trades

The strategy trades `bx-market:v2/SIM/BTCUSDT` (instrument ref `primary`) on one-minute last-price candles from the provider (candle series ref `main`). Every price and volume input comes from `bars`.

Shared nodes run in every phase. `swing` (`level.swing`, strength `swingStrength` = 5) gives the last confirmed swing low and swing high. `sweepWin` (`level.range`, lookback 6, current bar included) gives the lowest low of the last six bars. `atr` is a 14-bar ATR. `linreg` is a 60-bar linear regression and exposes `rSquared`. `volZ` is a 50-bar z-score of bar volume. `depthAbs` computes `swing:low - sweepWin:low`, and `depthAtr` divides that by `atr`, which gives the sweep depth in ATR units.

The phases are defined in the document's `phases` and `transitions` blocks.

- `scan` is the initial phase and holds only `swept`, which compares `bars:low < swing:low`. When `swept:out` fires, the graph moves to `armed`.
- `armed` holds `reclaim`, `depthMin`, `depthMax`, `choppy`, `volOk`, `setup`, `gate` and `timeout`. `timeout` is a `flow.timer` that ticks after `reclaimBars` (5) bars and does not fire immediately. If `gate` passes first, `buy` sends a market order, and `buy:filled` moves the graph to `manage`. If `timeout:tick` fires first, the graph returns to `scan` without trading.
- `manage` holds `oppHit` and `trim`. `protect` manages the position. When `protect:closed` fires, the graph returns to `scan`. `repeat` is enabled, so the cycle runs for the whole data set.

## Entry and exit rules

An entry needs all of these on the same bar while the graph is in `armed`:

- `reclaim`: the close is above `swing:low`, the level that was swept.
- `depthMin` and `depthMax`: `depthAtr` lies in the band [`minDepth`, `maxDepth`] = [0.15, 1.2] ATR. A smaller dip is noise. A larger one is a breakdown rather than a sweep.
- `choppy`: `linreg:rSquared` < `maxR2` (0.5). A good regression fit means a trend, and the strategy stays out.
- `volOk`: `volZ` > 0, so volume on the bar is above its 50-bar average.
- `cool` (`risk.cooldown`): no entry for 30 bars after a losing position closes (`afterAnyClose` is false, so a winning close does not start the cooldown).
- `daily` (`risk.dailyLoss`): the day's loss has not reached 2 % of balance.

`setup` joins the first four, and `gate` joins `setup`, `volOk`, `cool` and `daily`. `buy` is `onlyWhenFlat`, so it never adds to an open position.

`protect` (`risk.exit`) sets the stop at `sweepWin:low` minus 0.25 ATR, which is the sweep extreme less a small buffer. The target is 2R. After the trade has gained 1R, the stop trails to breakeven. A position still open after 90 bars is closed by the time stop. In `manage`, `oppHit` (`cond.cross`, direction above, confirmed on bar close) watches the close against `swing:high`. When it crosses, `trim` (`act.scaleOut`, fraction 50) closes half of the open quantity. The rest stays under `protect`.

## Sizing and risk

`buy` sizes with `riskPercent` at `riskPct` = 0.5 % of balance: the quantity is the risk amount divided by the distance from entry to the stop. `maxPercentOfBalance` is 20. The ceiling matters because the stop sits just under a shallow sweep. When the sweep is small and ATR is low, the stop is very close to entry, and risk-based sizing alone would produce a very large position. The cap limits the position to 20 % of the balance, whatever the stop distance.

## Reproduce

Base commit: `a0e400c` on `main`. Use the .NET SDK 10.0.405. Run every command from the repository root.

```sh
dotnet --version   # 10.0.405
dotnet build --configuration Release
dotnet test --configuration Release --no-build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/jinseokim-a-sweep-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/jinseokim-a-sweep-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/jinseokim-a-sweep-reclaim/backtest.json --output ./reports
```

The data comes from the repository's own generator. `write-sample-catalog` writes 20000 one-minute bars for SIM/BTCUSDT starting at 2025-01-01T00:00Z, from a random walk with start price 50000 and seed 7. The seed is fixed in code, so every machine gets the same bars. No external data is used. The same command writes the instrument definition the run uses, and its 0.001 maker and taker fee is where the 0.1 % in the figures below comes from.

`backtest.json` runs the venue SIM as a netting cash account with starting balances of 1000000 USDT and 10 BTC, `barExecution` set to `ohlcPath`. The run used a maker and taker fee of 0.001 (0.1 %). There are no parameter overrides. The engine writes `reports/jinseokim-a-sweep-reclaim/result.json`.

Both `documents validate` commands report the document as valid with 0 warnings. No C# was changed, so there are no new unit tests. CI's community-document validation step covers the document.

## What the run did

All money figures are in USDT.

| Figure | Value |
| --- | --- |
| Iterations (bars) | 20000 |
| Backtest period | 2025-01-01T00:01Z to 2025-01-14T21:20Z |
| Wall-clock | about 3 s |
| Orders / fills | 614 / 1405 |
| Positions | 119 (118 closed, 1 open at the end) |
| Winners / losers / breakeven | 47 / 71 / 0 |
| Win rate | 39.83 % |
| Average winner / average loser | 163.03309498 / -423.38005284 |
| Largest winner / largest loser | 474.37509602 / -2790.50701752 |
| Average holding time | 3111.86 s (51 m 51.86 s) |
| USDT equity start / end | 1,000,000.00 / 977,708.06970268 |
| USDT cash balance start / end | 1,000,000.00 / 879,664.73317686 |
| Total PnL | -22,291.93029732 (-2.2292 %) |
| Realized / unrealized PnL | -22,535.25950206 / +243.32920474 |
| Commissions | 46,988.70241657 |
| Pre-fee realized PnL | +24,453.44291451 |
| Max drawdown | 22,687.47875185 (2.2685 %) |
| Sharpe / Sortino | -17.283 / -11.908 |
| Profit factor | 0.254909 |
| Expectancy per round trip | -189.8087143 |
| BTC balance start / end | 10 / 11.035734 |

Before commissions, realized PnL was +24,453.44291451 (realized PnL plus commissions). Commissions of 46,988.70241657 turned that into a realized loss of -22,535.25950206. The strategy trades far too often for a 0.1 % taker fee. The winner and loser counts and averages in the table are after commissions. The open position is carried in BTC, which is why the USDT cash balance fell by more than the total PnL while the BTC balance rose by 1.035734, the size of the position still open at the last bar. USDT equity is the cash balance plus the value of that open position, and it ended at 977,708.06970268. The 10 BTC starting balance is tracked as a separate currency and is not part of the USDT figures.

Running the same command twice produced the same `result.json` byte for byte except the three wall-clock fields (`runStarted`, `runFinished`, `elapsedSeconds`). With those three keys removed and the rest written with sorted keys and no whitespace (Python `json.dumps(d, sort_keys=True, separators=(",", ":"))`), the two files hash identically (sha256 `b40f688211a8eda7c3c887fb2e4f90f0aac14e1d5c3f35607172358dcfab833d`). Every order, fill, position, account snapshot and statistic is identical between the two runs.

## What the graph did

These counters come from the document runtime's decision log of the same run.

| Counter | Count |
| --- | --- |
| `scan` -> `armed` (`swept:out`) | 484 |
| `armed` -> `scan` (`timeout:tick`) | 365 |
| `armed` -> `manage` (`buy:filled`) | 119 |
| `manage` -> `scan` (`protect:closed`) | 118 |
| `trim` (`act.scaleOut`, 50 %) orders submitted | 179 |
| `risk.cooldown` started (one per losing close) | 71 |
| `risk.exit` trail moves | 99 |
| Sizing decisions | 119 |

The counts are consistent with each other. Of 484 armed phases, 365 ended in a timeout and 119 reached the market. Every armed phase ended one of those two ways. The 119 entries match the 119 sizing decisions and the 119 positions in the result. 118 of them left `manage` through `protect:closed`, and the remaining one is the position still open at the end. The 71 cooldowns match the 71 losing positions. `trim` submitted 179 scale-out orders over 119 round trips. Each cross above the swing high closes half of what is left, so some trades were trimmed more than once. The log counts submissions, not fills and not the number of distinct round trips that took a scale-out.

## Interpretation

The sample catalog is a random walk. It contains no real liquidity sweep, no stop runs and no order flow behind a reclaim, so nothing here is a claim of profitability. The value of this run is that the graph, the phases and the risk rules behave as specified, and that the numbers are reproducible from the commands above.

# EMA pullback reclaim

A trend-following pullback entry written as a version 2 Bytex strategy document. It buys the first bar that closes back above the fast EMA while the fast EMA is still above the slow EMA, then manages the position with a stop under the recent dip low plus an ATR buffer, a 1.5R target, a breakeven trail after 1R, a time stop and a cooldown after every exit.

- Author: `@yongzheovo`
- Files: `strategy.json` (the strategy document), `backtest.json` (the runnable backtest configuration), `result.json` (the Engine's result for that configuration)
- Engine commit used: `0cc833dadc17d5e616a2109f1c7f184541184ab8` (main), .NET SDK 10.0.405

## Idea

A market that is trending up (fast EMA above the slow EMA) periodically dips. When the close falls to or below the fast EMA and then closes back above it, the pullback is treated as finished and the trend as resumed. The trade risks a fixed share of the balance; everything else — the stop, the target, the trail, the time stop and the cooldown — is defined in terms of the dip and the ATR at entry, so the same rules work on any price level without hand-tuned numbers.

## Market, data and timeframe

| | |
| --- | --- |
| Market | `bx-market:v2/SIM/BTCUSDT` — spot BTC/USDT on the simulated venue `SIM` |
| Candle series | `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` — 1-minute bars, last price, computed by the provider |
| Window | 2025-01-01 00:01:00 UTC → 2025-01-04 11:20:00 UTC (5000 one-minute bars, about 3.5 days) |
| Input | Simulated bars only, no ticks, no order book, no funding |

## Rules

All conditions are evaluated on bar close. Entries are market orders; exits are the protective orders the `risk.exit` node manages.

### Entry (`entry` phase)

1. **Trend filter** — `fast` EMA (20) is above `slow` EMA (200).
2. **Reclaim** — the close crosses **above** the `fast` EMA (`cond.cross`, direction `above`, confirm `barClose`): the previous close was at or below the fast EMA and the current close is above it, i.e. the first close back above the fast EMA after a dip to or below it.
3. **Cooldown** — at least 15 bars since the previous exit (`risk.cooldown`, after any close, winning or losing).
4. **Flat** — only when the account holds no position in the instrument (`onlyWhenFlat`).

All three conditions feed `cond.all`; the output triggers the buy.

### Position sizing

`riskPercent` sizing at 0.5 % of the free balance per trade: quantity = (0.5 % × balance) ÷ distance between the entry price and the stop level, capped at 25 % of the balance in notional (`maxPercentOfBalance`). The stop inputs reach the order node (`dip:low` → `buy:stop`, `atr:value` → `buy:atr`) and the same levels go to `risk.exit`, so the size and the stop are derived from the same distance.

### Exit and risk management (`manage` phase, `risk.exit`)

| Rule | Setting | Meaning |
| --- | --- | --- |
| Initial stop | anchor = dip low (`level.range`, 5-bar low including the entry bar), offset 0.5 × ATR(14) | Stop-market sell at `dipLow − 0.5 × ATR`, one stop per position |
| Target | 1.5 R | Limit sell at entry + 1.5 × (entry − initial stop). `R` is the initial risk per unit |
| Breakeven trail | enabled, after 1 R, to breakeven | Once the trade has been 1R in favour, the stop moves to the entry price; it never moves the other way |
| Time stop | 30 bars | A position still open 30 bars after entry is closed at market (`exitReason: market`) |
| Re-arm | `risk.exit` closed → back to `entry` | After any close, the cooldown gates the next entry |
| Position limit | one position at a time (netting, `onlyWhenFlat`) | No scale-ins, no shorts in this document |

### Parameters (`strategy.json`)

| Parameter | Default | Range | Role |
| --- | --- | --- | --- |
| `fastPeriod` | 20 | 5–100 | Fast EMA: pullback reference and reclaim trigger |
| `slowPeriod` | 200 | 50–500 | Slow EMA: trend filter |
| `dipLookback` | 5 | 1–60 | Bars in the dip-low window (current bar included) |
| `stopAtr` | 0.5 | 0–3 | ATR buffer below the dip low |
| `targetR` | 1.5 | 0.5–5 | Profit target in R |
| `timeStop` | 30 | 5–240 | Bars before a time exit |
| `riskPct` | 0.5 | 0.1–5 | Risk per trade, % of free balance |
| `maxAlloc` | 25 | 5–100 | Cap on notional per trade, % of free balance |
| `cooldownBars` | 15 | 0–240 | Bars with no entry after an exit |

`backtest.json` does not override any parameter; the values above are the ones in `strategy.json`.

## Backtest configuration and assumptions (`backtest.json`)

- **Venue** `SIM`, cash account, starting balances `100000 USDT` and `1 BTC`; no leverage; netting; no funding or liquidation possible on a cash account.
- **Fees**: the instrument's stored rates — maker 0.10 % and taker 0.10 % of notional. All entries and stops are taker; the target is a resting limit order.
- **Fill model**: `fillSizing: wholeFills`, `barVolumeShare: null`, `barExecution: ohlcPath`, `probFillOnLimit: 1`, `probSlippage: 0`, `latency: 0`. Every order fills its whole remaining size at the price where the bar path reaches it; liquidity on offer is ignored. This is stated explicitly because the simulator's default (`availableSize` with a 10 % bar-volume budget) produced partial fills on stop orders and ended the run with a `risk.exit` fault after 71 positions — see [Notes](#notes).
- **Data**: bars from `./catalog`, generated by the repository's own sample generator (below). The generator is deterministic: `TestData.RandomWalkBars` with **seed 7**, start price **50,000**, start time 2025-01-01 00:00:00 UTC, and the instrument `TestData.BtcUsdt()` (`SIM` BTC/USDT spot, price increment 0.01, size increment 0.000001, maker/taker 0.1 %).
- **Strategy**: `providerId: bytex.document`, `documentPath: examples/community/yongzheovo-ema-pullback-reclaim/strategy.json`, `strategyId: EmaPullbackReclaim-001`, run id `community-ema-pullback-reclaim`, module host `BACKTESTER-001`.

## Reproduce the figures

Run everything **from the repository root**.

```sh
# 1. Generate the input catalog (writes ./catalog)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the strategy document (structure + the catalog's instruments)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/yongzheovo-ema-pullback-reclaim/strategy.json --catalog ./catalog

# 3. Run the backtest (writes ./reports/community-ema-pullback-reclaim/result.json)
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/yongzheovo-ema-pullback-reclaim/backtest.json --output ./reports
```

Step 2 prints `EMA pullback reclaim: valid (0 warnings)`. Step 3 is deterministic for the figures below; only the wall-clock fields of `result.json` (`runStarted`, `runFinished`, `elapsedSeconds`) differ between runs. `result.json` in this directory is the file step 3 wrote.

## Results — what to check in `result.json`

Figures are in USDT unless stated otherwise.

| Figure | Value |
| --- | --- |
| Run | `community-ema-pullback-reclaim`, 5000 iterations in 0.41 s |
| `totalOrders` / `totalPositions` | 249 orders / 77 positions (all long, 77 closed, 0 open) |
| `trades.winRate` | 31.2 % — 24 winners, 53 losers |
| `trades.averageWinner` / `averageLoser` | +42.18 / −93.94 |
| `trades.averageDurationSeconds` | 1107.3 s (18 min 27 s) |
| USDT `startingBalance` → `endingBalance` | 100,000.00 → 96,033.53 |
| USDT `totalPnl` (`returnPercent`) | −3,966.47 (−3.97 %) |
| USDT `totalCommissions` | 3,776.09 |
| USDT `maxDrawdown` (`maxDrawdownPercent`) | 3,995.10 (3.99 %) |
| USDT `profitFactor` / `expectancy` | 0.20 / −51.51 per trade |
| BTC | 1.00 → 1.00 (unchanged: every trade buys and later sells the same quantity, so the starting 1 BTC is still there) |
| `faultedStrategies` | empty |

Order mix: 77 market buys (entries), 77 stop-market sells and 77 limit sells (the protective stop and target of each position), 18 market sells (time-stop exits). Exit reasons of the 77 positions: `stop` 38, `target` 21, `market` 18.

### Reading the result honestly

The window is a synthetic random walk, so there is no real edge in it to harvest, and the fee assumption is expensive: 0.10 % per side on every fill. Commissions (3,776.09 USDT) account for almost the whole loss — before commissions the account is down about 190 USDT (−0.19 %). The rules are doing what they claim — cutting losers at the dip-low stop (38 of 77), taking 21 targets at 1.5R, keeping the average win (42) well inside the 1.5R geometry while capping the tail risk per trade at 0.5 % of the balance — but on this data the fee drag dominates: 77 round trips in three and a half days on a 1-minute chart is far more turnover than a 0.1 %-per-side fee can carry. A user of this document would run it on a real instrument with a lower fee tier (the taker rate is the larger cost of the two) and fewer, higher-timeframe signals; the parameters are exposed so that can be tested without editing the document.

## Notes

- **Whole-fill assumption.** With the simulator default `fillSizing: availableSize` and the default 10 % bar-volume budget (`barVolumeShare: 0.10`), the same document and catalog ran 71 positions and then the strategy faulted with `System.ArgumentException: Order quantity must be positive` thrown from `risk.exit` → `ExitNode.CoverResidual` after a stop order that filled in several pieces. The run stopped trading for the rest of the window (the summary reads `STOPPED: <strategy> faulted`). Setting `fillSizing: wholeFills` (and `barVolumeShare: null`, which is then unused) removes the partial fills and the run completes cleanly, 77 positions. The fault is reproducible with `fillSizing` left at its default; it is filed as a separate issue against the repository so the document engine's `risk.exit` can be fixed. The figures in this README are from the `wholeFills` run only.
- **No look-ahead.** Every entry condition is a bar-close condition (`confirm: barClose`, EMA/ATR/range values include the current bar), and orders fill at the next price the bar path reaches — the entry is a market order submitted on the signal bar's close.
- **Originality.** The document is written for this submission; it is not a copy of `examples/` with changed numbers: the entry is a pullback *reclaim* of the fast EMA inside a slow-EMA trend filter with a dip-low anchored stop, an R-multiple target, a breakeven trail, a time stop and a post-exit cooldown wired together through `risk.cooldown`.
- AI tools were used while preparing this entry; the commands above were run locally on the final files.
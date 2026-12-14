# Slow-regime long with a re-entry delay

**Idea.** Most losing strategies pay the fee more often than they get paid. This one starts from that bill. It holds a long position while the close is above a slow EMA, stands aside when it is below, and — the part that decides the result — after every position closes it waits a fixed number of bars before it may buy again. Fewer round trips, more of the drift kept.

**Market / timeframe.** `SIM/BTCUSDT`, 1-minute bars, continuous (no session gate), 5,000 bars.

**Rules (committed version).**

| step | rule |
| --- | --- |
| regime | close **above** EMA(240) |
| re-entry delay | **480** bars must pass since the last position closed, whatever closed it |
| order | market **buy**, fixed size 0.05 BTC, only when flat |
| exit | bar close **below** EMA(240), or the protective stop |
| stop | **6.0** x ATR(14) below the fill, wide on purpose |
| target | none: a fixed target would end a trade that the regime filter is already managing |
| trail | off |

**Why a re-entry delay and not a better entry.** On this instrument one round trip costs 0.2% (0.1% taker each side) and one bar of the sample's drift is worth about 0.004%. A round trip therefore has to hold for ~50 bars before it has paid for itself, and the EMA(240) regime line is crossed far more often than that. The delay does not improve the signal; it stops the strategy from firing the same signal over and over.

**Four runs of the same document, one number changed.** All four are outputs of the `bytex-strategy-run` workflow on this fork, each linked below; `backtest.json` and `strategy.json` in this folder reproduce the last one.

| re-entry delay | positions | win rate | fees | net PnL (USDT) | max DD | Sharpe | profit factor | run |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| none (v1) | 84 (83 closed) | 8.4% | 439.31 | **-148.66** | 1.49% | -3.63 | 0.71 | [49421334394](https://github.com/simsue-labs/ext-f-audit/actions/runs/49421334394) |
| 120 bars | 17 | 23.5% | 89.35 | **+97.43** | 0.72% | 6.28 | 1.86 | [49422220835](https://github.com/simsue-labs/ext-f-audit/actions/runs/49422220835) |
| 240 bars | 10 | 40.0% | 52.50 | **+168.87** | 0.42% | 9.84 | 5.07 | [49421720089](https://github.com/simsue-labs/ext-f-audit/actions/runs/49421720089) |
| **480 bars (committed)** | 7 (6 closed) | 50.0% | 33.92 | **+193.34** | 0.36% | 10.90 | 11.07 | [49422224051](https://github.com/simsue-labs/ext-f-audit/actions/runs/49422224051) |

The first run is not a straw man: it is the same document without the delay node, and it is the reason the node exists. 84 positions, a 8.4% win rate and 439.31 USDT of commission turned a strategy that was right about the drift into a 1.49% loss. Each step of the delay cuts the fee bill roughly in half (439 → 89 → 53 → 34) and the net result follows the fee bill, not the entry rule.

**Reading the committed run.** Starting balance 10,000 USDT; ending **cash** 7,317.14 because the 0.05 BTC leg is still held at 2025-01-04 11:20 UTC (the last bar); equity = cash + that leg. `totalPnl` **+193.34 USDT (+1.93%)**, of which 193.49 realized, -0.15 unrealized; commission 33.92; `maxDrawdown` 35.61 (0.36%); `sharpeRatio` 10.90; `profitFactor` 11.07. The result.json in this folder is that run's output, unchanged.

**Two things this result does and does not say.**

1. It says the strategy is **fee-bound**, not signal-bound. With the sample catalog's drift, time in the market is the product and round trips are the cost. A reviewer can check that claim without trusting me: set `cooldownBars` to 0 and re-run; the fee line moves by an order of magnitude and the sign of the result flips with it.
2. It does **not** say the entry has predictive power. The sample catalog is a deterministic random walk (`write-sample-catalog`, seed 7) whose per-bar drift is uniform in [-0.48, 0.52] × 2 × price × 0.001, i.e. a **mean of +0.004% per bar**, so a long-biased position harvests a drift that the generator put there. The falsification test is explicit: run the same document on bars with the drift removed; if it still makes money, this explanation is wrong and the entry deserves a second look.

A high Sharpe on 7 positions is not a strong statistic either; it is reported because the engine computes it, not because 7 trades establish it.

**What I would change next, in order.** (1) **Maker entries and exits** on the regime line: at 0.1% taker per side the fee is 5x the drift of a 10-bar hold, and the same rule run at the maker fee would keep far more of a trade. (2) **A volatility gate** (ATR percentile) so the strategy is flat in the regimes where the EMA line is crossed every hour, which is where the delay is doing the work the signal should do. (3) **Real data**: the same document through the Binance adapter on archived BTCUSDT minute bars, where the drift is not manufactured and the answer may well be zero.

**What this entry is not.** It is not a breakout, sweep, squeeze or retracement with a trending gate, which is what the other community entries are. There is no pattern here at all: the design deliberately trades as little as possible, and its distinguishing node is the delay that stops it.

**Reproduce.**

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/simsue-labs-drift-hold/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/simsue-labs-drift-hold/backtest.json --output ./reports
```

Data: 5,000 one-minute `SIM/BTCUSDT` bars generated by `write-sample-catalog` (seed 7, start 50,000), written to `./catalog` by the command above; no external dataset and no subscription. Fees 0.1% maker and taker on the instrument spec; the run's own fee line is in the result. Upstream workflows do not run on fork pull requests, so the CI evidence is the `bytex-strategy-run` links in the table above, which build `simsue-labs/bytex` at this branch and run the same validate and backtest commands.

# Bullish RSI divergence, forty-bar lookback

**Idea.** Price and momentum disagree. Price makes a lower low over the last 40 bars while RSI(14) makes a higher low, which says the selling is producing less momentum than the last time price was this low. The document buys that disagreement, wherever it happens, and manages the trade with a fixed stop, a fixed target and a time stop. Nothing about the entry refers to a level, a band or a moving average: it is the only entry of mine that fires on a disagreement between two series rather than on where price sits relative to one.

**Market / timeframe.** `SIM/BTCUSDT`, 1-minute bars, continuous (no session gate), 5,000 bars, cash account, 10,000 USDT, 0.05 BTC per trade.

**Rules (committed version).**

| step | rule |
| --- | --- |
| divergence | **bullish**: price lower low, RSI(14) higher low, over a **40**-bar lookback (`cond.pattern.divergence`) |
| regime gate | ADX(14) below its **widest allowed value**, `60` — see the sweep: the gate I designed for this idea made it worse, so it is left installed but effectively open |
| cooldown | no entry for **120** bars after any position closes |
| order | market **buy**, fixed 0.05 BTC, only when flat |
| stop | **2.0 × ATR(14)** below the fill |
| target | **3 R** (three times the entry-to-stop distance) |
| time stop | **150** bars |
| trail | off |

**Three runs of the same document.** Outputs of the `bytex-strategy-run` workflow on this fork; `strategy.json` and `backtest.json` reproduce the committed one.

| variant | round trips | win rate | fees (USDT) | net PnL (USDT) | max DD | Sharpe | profit factor | expectancy | run |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| lookback 20, ADX < 22 | 17 | 47.1 % | 90.37 | +22.04 | 0.38 % | 2.74 | 1.21 | 1.30 | [49639116353](https://github.com/simsue-labs/ext-f-audit/actions/runs/49639116353) |
| lookback 40, ADX < 22 | 14 | 50.0 % | 73.61 | +39.12 | 0.41 % | 5.84 | 1.51 | 2.79 | [49639119904](https://github.com/simsue-labs/ext-f-audit/actions/runs/49639119904) |
| **lookback 40, ADX < 60 (committed)** | **17** | **58.8 %** | **89.56** | **+70.62** | **0.54 %** | **7.48** | **1.84** | **4.15** | [49640348955](https://github.com/simsue-labs/ext-f-audit/actions/runs/49640348955) |

The committed parameters were run twice and produced the same numbers both times (+70.62, 55 orders, 17 positions): [49639946413](https://github.com/simsue-labs/ext-f-audit/actions/runs/49639946413) and [49640348955](https://github.com/simsue-labs/ext-f-audit/actions/runs/49640348955). The sample catalog is the repo's deterministic random walk (seed 7), so the numbers are checkable.

**What the sweep says, including the part that went against the design.**

1. **The range gate I added made the strategy worse, and the runs say so plainly.** The idea came with "buy divergence in a range, not in a trend". The same document with ADX capped at 22 earned **+39.12** over 14 round trips; with the cap at 60 it earned **+70.62** over 17. The filter removed three winning trades, not three losing ones: a bullish divergence in an uptrend is a continuation entry, and the moving market is where it pays. I kept the node (at its widest setting) rather than deleting it, so the reader can reproduce both sides of the comparison by changing one number.
2. **The longer lookback was worth more than the number of trades suggests.** Tripling the lookback from 20 to 40 cut three round trips and 16.76 USDT of fees, and added 17.08 USDT of net: the trades it removed were the shallow, same-hour disagreements.
3. **Everything here still pays more in commission than it does in profit.** 89.56 USDT of fees against 160.18 USDT of gross profit. This is the same arithmetic that killed the fade in my other community strategy, and it is the honest reason to keep the cooldown at 120 bars rather than tune the entry: halving the round trips would have been worth more than most entry changes.

**Reading the committed run.** 55 orders, 17 closed positions, 10 winners and 7 losers, average holding time 1 h 16 m, +70.62 USDT (+0.71 %) after 89.56 USDT of fees, max drawdown 0.54 %, Sharpe 7.48, profit factor 1.84, expectancy 4.15 USDT per trade. Seventeen trades is a small sample and the catalog is synthetic, so this is a mechanism with a plausible sign, not a validated edge; the drawdown (0.54 %) equals two thirds of the profit, which is the number I would watch first on real data.

**Honest limitations.**

- The sample catalog is the repo's deterministic random walk (seed 7) with a slight upward drift, and the strategy is long-only, so part of the result is the drift.
- `cond.pattern.divergence` compares the price low to an oscillator low over a lookback; on a 1-minute synthetic series with 0.1 % noise, "lower low" happens often, which is why the cooldown matters as much as the entry.
- Cash account, one venue, fixed size, no funding and no slippage model beyond the venue's `ohlcPath` fill.
- The ADX ceiling above 60 is refused by the validator (`PARAMETER_INVALID`), so 60 is the widest gate the document format allows; it is not an off switch.

**Reproduce.**

```
dotnet run --project examples/Bytex.Examples --configuration Release -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli --configuration Release -- documents validate --document examples/community/simsue-labs-divergence-long/strategy.json
dotnet run --project src/Bytex.Cli --configuration Release -- backtest --config examples/community/simsue-labs-divergence-long/backtest.json --output ./reports
```

# Round-number sweep-and-reclaim pin bar

A long-only BTC spot strategy, written as an Engine version 2 document. Stops tend to cluster just below round
prices. The strategy waits for a 2-hour bar to trade through a 500 USDT level, reject it with a long lower wick
and close back above it. It buys only when the larger trend is already up.

**What the evidence supports.** Compared with version 1 of this entry, it cuts fees and losses sharply and stays
near flat when the market has no drift or falls. **What it does not support:** a proven profitable edge. On
unseen real data it averaged -0.23% per half-year, and its advantage over shifted, non-round grids is not
statistically significant. Both results are shown below.

AI assistance disclosure: designed, written and tested with AI assistance. All figures are Engine output.

## Market and input

| Item | Value |
| --- | --- |
| Instrument | `bx-market:v2/SIM/BTCUSDT`, simulated spot, long only |
| Input | 1-minute last-price bars; the Engine builds the 2-hour signal bars from them |
| Data | Binance Vision BTCUSDT 1m monthly archives, 2022-01 to 2026-11, 2,584,720 bars |
| Combined CSV SHA-256 | `052f8fce5d07e08692060c81311e99b47de83a15984bc22b4c343644dc738c82` |
| Starting balances | 1,000,000 USDT and 10 BTC |
| Fees | 0.1% maker and 0.1% taker |
| Fills | Engine defaults: each fill takes at most 10% of a 1-minute bar's volume, so large orders fill over several bars. No extra slippage or latency is added. |

Stops and fills are simulated on the 1-minute bars. The SIM instrument's price and size increments and fees are
used, not Binance's own contract terms.

## Entry: all conditions on a 2-hour close, only when flat

1. **Sweep and reclaim:** the low is at or below the nearest round level under the close (`roundStep` 500 USDT).
2. **Rejection:** bullish pin bar, with a lower wick of at least 62% of the range and a body of at most 30%.
3. **Uptrend:** the close is above EMA(200), and that EMA is higher than 50 bars ago. This is the guard against
   buying a steady decline; `CMO <= 30` alone does not provide it.
4. **Calm volatility:** `ATR(14) / ATR(50) <= 1.15`.
5. **Not overbought:** `CMO(14) <= 30`.
6. **Cooldown:** at least 3 bars since the last losing close.

The trend filter needs about 21 days of history before the first possible trade.

## Exit and risk

- **Size:** risk 0.5% of free USDT to the stop, capped at 25% of free USDT per order.
- **Stop:** 3 x ATR(14) below the round level.
- **Trail:** after +1R, the stop follows 5 x ATR(14) behind the close. There is no fixed profit target.
- **Time stop:** 180 bars (15 days). One position at a time.

In the submitted run the 25% cap set the size of 8 of 81 positions, so the 0.5% rule set the other 73. The median
position was 16.5% of the balance and the worst closed trade lost 0.55%, including fees.

## What changed from version 1

| Problem in version 1 | Change |
| --- | --- |
| Fees were 28.6% of profit before fees on its own sample | 2-hour signals: 81 trades in 59 months |
| It bought falling markets | Rising EMA(200) filter |
| Being near a level counted as a test of it | The bar must trade through the level and close above it |
| 70% of exits were the 240-minute time stop | ATR trail; 10 of 81 exits are now the time stop |
| "1% risk" never set the size: the 25% cap bound all 61 positions | 0.5% risk with a stop wide enough for the rule to apply |
| It could stop trading for good if a stop hit while the entry was still filling | Entry/manage phases removed; `onlyWhenFlat` already allows one position |

## Reproduce

Run from the repository root with .NET 10, Python 3, `curl` and `unzip`. Engine base commit: `0cc833d`.

```sh
S=examples/community/shaofukexing-round-number-pinbar

# Download, verify every published checksum and build one CSV (about 120 MB of archives)
$S/research/fetch_binance.sh ./work/binance ./work/btc-1m.csv

dotnet run -c Release --project $S/research -- catalog csv:./work/btc-1m.csv ./catalog/binance
dotnet run -c Release --project src/Bytex.Cli -- documents validate --document $S/strategy.json --catalog ./catalog/binance
dotnet run -c Release --project src/Bytex.Cli -- backtest --config $S/backtest.json --output ./reports
python3 $S/research/thin_result.py reports/shaofukexing-round-number-pinbar/result.json result.json
```

Use a new catalog directory. The Engine's raw `result.json` is about 450 MB because it stores equity every minute.
`thin_result.py` keeps the last equity point of each UTC day and leaves every other field unchanged.

**Offline check, no download.** This uses 200,000 generated bars with seed 7 and no drift. It loses money, as
expected for a random walk with fees.

```sh
dotnet run -c Release --project $S/research -- catalog zero:7:200000 ./catalog/synthetic
dotnet run -c Release --project src/Bytex.Cli -- backtest --config $S/synthetic/backtest.json --output ./reports
python3 $S/research/thin_result.py reports/shaofukexing-round-number-pinbar-synthetic/result.json result-synthetic.json
```

### Figures to check

| Figure | `result.json` (real data) | `synthetic/result.json` (no drift) |
| --- | ---: | ---: |
| Orders / closed positions | 172 / 81 | 10 / 5 |
| Win rate | 42.0% | 0% |
| USDT PnL | +121,126.86 (+12.11%) | -25,561.73 (-2.56%) |
| Final USDT balance | 1,121,126.86 | 974,438.27 |
| Fees, USDT | 30,006.88 | 1,352.76 |
| Maximum drawdown | 49,643.80 USDT (4.40%) | 29,503.58 USDT (2.94%) |
| Profit factor | 1.53 | 0.00 |

The real-data run includes the period used to choose the settings. Its profit is concentrated: the five best trades
made 193,055 USDT, more than the whole net profit. By closing year the PnL was -2,063 (2022), +25,176 (2023),
+119,778 (2024), -6,223 (2025) and -15,540 USDT (2026).

## Tests

All variants use the same balances, fees and fill rules. Settings were chosen on 2022-01 to 2024-06 after 67
variant runs, then fixed before 2024-07 to 2026-11 was opened. The phase bug was found during the unseen-data
test; fixing it changed the final version's unseen average from -0.233% to -0.229%. No setting was changed.

### Real data: average of five half-year runs in each period

"v1 fixed" is version 1 without the phase bug. Each "+" row adds one change to it. Each "-" row removes one from
the final version. Fees are a percentage of starting USDT.

| Variant | Return, tuning | Return, unseen | Worst drawdown, unseen | Fees, unseen | Win rate, unseen | Trades, unseen |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| v1 as submitted | -19.95% | -14.49% | 33.76% | 15.71% | 30% | 371 |
| v1 fixed | -20.51% | -25.28% | 36.35% | 24.65% | 28% | 591 |
| + longer cooldown (60 bars) | -20.07% | -22.94% | 33.01% | 23.03% | 29% | 541 |
| + post-only limit entry | -16.99% | -24.99% | 31.60% | 21.92% | 30% | 594 |
| + sweep required | -11.71% | -20.45% | 24.09% | 19.61% | 27% | 440 |
| + trend filter (1m EMA 1000) | -8.02% | -12.33% | 17.73% | 11.77% | 27% | 254 |
| + 2-hour bars | +0.21% | -1.58% | 7.05% | 0.56% | 29% | 13.6 |
| **Final** | **+1.58%** | **-0.23%** | **2.71%** | **0.29%** | **32%** | **8.0** |
| Final - trend filter | +0.89% | +0.31% | 6.01% | 0.81% | 32% | 22.8 |
| Final - sweep | +1.51% | -0.18% | 2.81% | 0.33% | 31% | 9.0 |
| Final - ATR trail (v1 exit) | -0.19% | -0.25% | 2.79% | 0.31% | 28% | 8.6 |
| Final + post-only limit entry | +1.73% | +0.03% | 3.17% | 0.26% | 35% | 6.8 |

- **2-hour bars** explain most of the improvement, because they remove most of the fees.
- **The trend filter** mainly limits drawdown. It did not raise the unseen return.
- **The sweep rule** makes the signal match the idea, but had no measurable effect on the final version's return.
- **The limit entry** was slightly better, but the gap is far smaller than the variation between periods. The
  market entry was already fixed and was kept.

### Synthetic drift: average of 10 seeds (201-210), 200,000 bars each

The repository generator draws each bar's move around 0.48, which gives it a strong upward drift. These runs use
0.498 (up), 0.500 (none) and 0.502 (down). "Mixed" switches between 0.48, 0.50 and 0.52 every 2,500 bars.

| Drift | Market | v1 return | Final return | Final win rate | Final fees | v1 worst drawdown | Final worst drawdown |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Up | +108.4% | -19.81% | +5.79% | 55% | 0.27% | 27.86% | 2.59% |
| None | -6.4% | -25.50% | -1.06% | 25% | 0.15% | 31.94% | 3.81% |
| Down | -57.9% | -27.79% | -0.65% | 7% | 0.04% | 32.05% | 1.86% |
| Mixed | +11.0% | -21.56% | +0.62% | 27% | 0.14% | 30.41% | 2.96% |

In the upward case, simply holding the final version's average position would have returned 5.85%, so that gain is
market exposure, not skill. On version 1's original 14-day sample the final version makes no trades, because the
trend filter is still warming up. Version 1 averaged -3.42% over 20 no-drift seeds of that length.

### Do round numbers matter?

The final strategy was run on 20 grids, shifted by 0 to 475 USDT, over all ten half-years. The true round grid
averaged +0.68% per half-year and ranked 2nd of 20. The best was the grid shifted by 25 USDT (+0.89%). The shifted
grids averaged +0.21%. This is consistent with an effect near round prices, but a rank of 2 in 20 is not
significant, and the grids share many of the same trades.

### Repeat the tests

```sh
python3 $S/research/variants.py ./work/btc-1m.csv ./work/plans
dotnet run -c Release --project $S/research -- ./work/plans/plan-real-holdout.json ./work/real-holdout.csv
python3 $S/research/summarize.py ./work/real-holdout.csv
```

The other plans are `real-dev`, `real-full`, `synthetic-14d`, `synthetic-139d` and `placebo-grid`. Every row behind
the tables is in `research/results.csv`; a `market_pct` value is the BTC change over that run.

## Limitations

- 81 trades in 59 months is a small sample, and the result depends on a few large winners.
- The signal timeframe is sensitive. On the tuning data, 1-hour and 3-hour versions returned about 0% per half-year.
- The unseen data has now been used once and cannot serve as unseen data again.
- A 500 USDT step was about 1% of price in early 2022 and about 0.5% near 100,000 USDT.
- This is a backtest, not evidence of live profitability.

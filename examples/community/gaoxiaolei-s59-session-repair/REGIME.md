# Why did the alignment trade flip sign?

**The difference was in trades that reached the time exit.** In 2023 those trades earned 10,602.60 USDT more than in 2022. Aggregate stop losses also increased by 1,818.53 USDT. Only 65 of 190 trades were profitable in 2023. The apparent yearly pattern did not justify replacing the default strategy.

[Protocol](regime-plan.md) · [Warm-up comparison](regime-warmup.md) · [Annual results](regime-annual.csv) · [144 runs](regime-runs.csv) · [Market states](regime-states.csv) · [Reproduction](#reproduce)

## Which trade is this?

This study starts from the **no-target alignment** experiment in the [previous study](TREND.md). It is separate from the one-minute JSON example and the version with a 4% target. Alignment buys at the next 15-minute close after an hourly breakout above the previous six hours, a close above the preceding 15-minute high and an uptrend on completed four-hour candles. A signal reserves 48 hours even if blocked or closed early. A 2% stop and a 192-bar time exit remain active.

Each asset-year starts flat with 100,000 USDT. The backtest caps entry size at 5% of free cash, 5,000 USDT of intended notional and one million units. The [account brake](Brake/SessionBrake.cs) halves order size at 0.5% closed-equity drawdown, suspends new orders at 1% and pauses until UTC day +3 after three losses. These thresholds do not bound intratrade drawdown. Totals sum distinct simulated accounts.

## Replaying 2022 and 2023

All 329 original positions and their orders and fills reproduced. The table shows the underlying asset’s price change for context. That change is only known after year-end. It is never an input. All money figures below are net USDT.

| Asset | Year | Spot change | Stops / trades | Net | Net excluding best three trades in this block |
|---|---|---:|---:|---:|---:|
| BTC | 2022 | −64.2% | 25 / 37 | −1,051.22 | −1,473.43 |
| BTC | 2023 | +155.6% | 25 / 67 | +2,889.58 | +459.29 |
| ETH | 2022 | −67.5% | 41 / 57 | −807.33 | −2,064.43 |
| ETH | 2023 | +90.8% | 28 / 64 | +961.81 | −552.86 |
| SOL | 2022 | −94.1% | 35 / 45 | −644.56 | −1,913.77 |
| SOL | 2023 | +920.3% | 43 / 59 | +2,429.58 | −1,086.18 |

![Pooled net results by exit type](regime-exits.svg)

- **Fewer stops as a share of trades.** In 2022, 101 of 139 positions stopped out. Only 38 reached the time exit, earning 5,356.00 USDT against stop losses of 7,859.10 USDT. In 2023, 96 of 190 stopped out. The other 94 earned 15,958.60 USDT against stop losses of 9,677.63 USDT. The change in both frequency and size matters.
- **A few winners carried the year.** The best three 2023 trades across all assets earned 3,908.58 USDT, about 62% of the combined profit. After deleting those three, 2,372.39 USDT remained. The table instead removes three per block. Neither diagnostic reruns the brake. The median trade remained a loss in every block.
- **Risk control changed exposure.** Without the brake, the same capped orders made −3,764.11 USDT in 2022 and +8,720.92 in 2023. With the brake those totals were −2,503.10 and +6,280.97. Risk control softened losses and reduced upside. Two calendar years cannot establish a causal market law.

## A state available before the trade

The [optional C# node](Brake/RegimeNode.cs) uses 31 complete UTC days. The latest close must exceed its 30-day average and that average must be rising. The second condition is equivalent to the latest close exceeding the one 30 days earlier. A tie fails. The comparison excludes the entry candle. For a 00:00 decision the new day’s first 15-minute close can execute the trade but cannot determine its state. A data gap invalidates the affected day and restarts the count.

The primary experiment starts each block without history. The separate [warm-up diagnostic](regime-warmup.md) supplies the previous December’s 31 native Binance daily closes, without any prior orders or brake state. It was added after inspecting development results and before fetching the holdout. This isolates missing year-start history. It cannot select a new default. In 2023, just waiting for complete history reduced base net from +6,280.97 to +1,358.99. Filtering for the uptrend then produced −390.67. Adding December history lifted that to +1,707.99. The order sequence and future brake state change with each intervention.

## Held-out assets

BCH, TRX, XLM and SUI had not appeared in the previous submission. Each starts afresh in 2024, 2025 and January–November 2026. The last segment follows the previous alignment study in time. Dates overlap other experiments and common price shocks can move assets together. These 12 blocks are historical tests, not independent live trials.

### What the signal alone suggested

Before applying exits and sizing, 320 eligible uptrend setups averaged **+72.71 bp** over 48 hours after the same proportional charges and one adverse tick per side. The other 398 ready setups averaged −52.41 bp. The 59 cold setups are separate. The trend median was −31.69 bp and the mean fell to +19.46 bp after deleting the three best marks. Only seven of twelve blocks had positive average marks.

The descriptive 95% month-bootstrap interval for the trend mean was [−40.59, +195.39] bp. The paired trend-minus-other interval was [−4.04, +262.90] bp. Both include zero. These marks compare fixed endpoints without early stop exits, account sizing or liquidity limits. They do not establish a profitable trading rule.

### What actually traded

| Held-out rule | Trades | Net USDT | Net / trade | Positive blocks | Worst block drawdown |
|---|---:|---:|---:|---:|---:|
| All signals, no brake | 777 | −4,510.11 | −5.80 | 3/12 | 4,325.41 |
| All signals with brake | 523 | −620.56 | −1.19 | 3/12 | 2,957.87 |
| Warm-up alone with brake | 481 | −1,011.01 | −2.10 | 3/12 | 2,957.87 |
| Daily trend with brake | 290 | +2,637.90 | +9.10 | 4/12 | 2,856.07 |
| Daily trend without brake | 320 | +3,046.23 | +9.52 | 5/12 | 2,856.07 |
| Daily trend at double cost | 248 | −508.05 | −2.05 | 4/12 | 2,888.83 |
| December history with brake | 288 | +59.21 | +0.21 | 3/12 | 2,856.07 |
| December history at double cost | 269 | −1,927.84 | −7.17 | 3/12 | 2,888.83 |

**Keep the default unchanged.** The daily filter turned a held-out loss into a gain, but only 4 of 12 blocks were positive. Net P&L was +2,747.05 USDT in 2024, +535.07 in 2025 and −644.22 in January–November 2026. Removing the three best positions leaves −2,717.05 USDT. The 95% month-bootstrap interval for the 9.10 USDT mean was [−15.13, +33.51]. The separate development filter lost 271.08 USDT. The signal did not meet the predeclared criteria.

**Concentration.** The largest gain was 2,482.67 USDT on TRX entered December 2, 2024. Removing TRX entirely leaves −1,254.88 USDT. The three best trades came from TRX and XLM. These deletions describe sensitivity and leave subsequent trades unchanged. They were never used to change the coin list.

**Separating selection from risk.** Of 320 eligible setups, the brake paused 17, halted 13 and halved 110 of the 290 orders it allowed. Net per trade improved by 11.20 USDT versus waiting for sufficient history alone. The paired interval for that improvement was [−2.01, +23.45] USDT. The unbraked filtered rule made more money and had the same worst block drawdown, in TRX 2024. The brake never scaled down or blocked an entry in that particular block.

**Boundary sensitivity.** Supplying December history cut the standard-cost total from +2,637.90 to +59.21 USDT. The seeded version made +1,827.58 in development. An indicator that starts empty each January may avoid losing trades by construction. The comparison is exploratory. No lookback, stop or asset was changed after inspecting the holdout.

All sampling intervals use 10,000 joint draws of UTC entry months, retaining all assets together and including empty months, with seed 2718. There are only 35 holdout months. The paired estimate compares two means in each resampled calendar. These intervals describe the observed sequence of trades and do not rerun the brake in a rearranged market history. The local protocol was fixed before testing the filter. Trading code and thresholds were locked before downloading any of these four assets. The additional December comparison cannot promote the rule.

Costs include a 10 bp fee and a 2 bp slippage allowance on every fill. The venue fee model charges both together. Bytex additionally applies one adverse tick to eligible market fills. Stress doubles the proportional costs, keeping the one-tick model. Tick sizes and account rules are fixed in the protocol. The simulation does not reconstruct historical spreads, queue priority or the true intrabar path. A gap can extend a 192-bar exit beyond 48 hours.

## Reproduce

Use [Bytex 1.0.1 and the pinned source](README.md#reproduce), .NET 10 and Python 3.10+. Run from the engine root with a fresh output directory. The [runner](regime.py) checks [230 monthly SHA-256 hashes](regime.sha256) for [Binance spot klines](https://data.binance.vision/?prefix=data/spot/monthly/klines/). It uses 212 months of 15m candles and 18 prior December daily archives. To rerun offline place those ZIPs under the output directory’s cache subdirectory.

```sh
set -e
entry=examples/community/gaoxiaolei-s59-session-repair
dotnet build -c Release -m:1
dotnet test "$entry/Brake.Tests" -c Release -m:1
python3 -B -m unittest discover -s "$entry"
for sample in dev test; do
    for phase in signals engine verify; do
        python3 -B "$entry/regime.py" "$phase" "$sample" --root ../daily-study --jobs 3
    done
done
python3 -B "$entry/regime_attribution.py" ../daily-study
```

- The 15m reader uses exclusive UTC right edges and handles the change to microseconds in 2025. The three 2023 development blocks each have six missing slots on March 24 including a shortened empty candle. No prices are interpolated. The holdout has zero missing slots.
- Each output folder holds signals, the December reference, generated strategy documents, backtest configurations, orders, fills and positions. The Python verifier independently scans signals, reconciles individual fills including partial fills, checks cash, size, commissions and ending inventory and compares the six base rows against the earlier results. The final command rebuilds the annual totals and chart.
- In the runs file, raw and base use all entries without and with the brake. Ready requires enough daily history. Trend adds direction. Cap keeps the filter without the brake. Stress doubles proportional costs with the brake. Seeded and seeded_stress use the previous December. The states file groups raw trades before the brake. Its 48-hour marks exclude incomplete paths and do not simulate exits. Annual mean and median basis points use realized net divided by actual buy notional per trade.

# Session repair experiments

## Test design

Use the same Bytex release, fill model, 10 bp fee per fill, 10% participation limit, 100,000 USDT initial cash and independent flat starts in each block. The [archive manifest](archives.sha256) pins 177 Binance Vision spot one-minute ZIPs. Timestamps are checked at both ends of each minute, including the change to microseconds in 2025. No candle is interpolated. Exclude March 24, 2023 across the three markets (12:40–13:59 UTC missing). Exclude February 14, 2023 only on SOL (16:39 UTC missing). Consequently the SOL test has one fewer day. All 2026 numbers cover January through November without annualization.

## Execution controls

[controls.py](controls.py) reruns five configurations on each of the same 15 blocks. These are exploratory comparisons on previously seen data. The signal and exits are fixed. The default portable document adds the first-signal ATR check, room to the running high and a post-loss cooldown. The first two filters use only prices through the decision close. The last uses actual closed trades, so each variant can take a different path.

- Removing the 25 bp room requirement while keeping cooldown and ATR increases commissions from 4,811.38 to 11,374.67 USDT. The requirement improves net results in all 15 comparisons. Gross P&L falls by 637.76 USDT. Fewer orders explain most of the difference.
- Removing cooldown while keeping the other two checks raises trade count from 957 to 1,031. Cooldown improves net P&L in 10 of 15 blocks and drawdown in nine. Doubling the fee to 20 bp per fill on the default changes which closes are losses and which subsequent trades are skipped.
- The default beats an equal-count random subset of the original trades in seven blocks. The brake version beats that reference in eight. The benchmark is the original net multiplied by the ratio of trade counts. It cannot model re-sizing or the timing of losses.
- Adding the C# brake improves net results in nine blocks and drawdown in ten. Each accepted order is submitted to the engine with its actual reduced quantity. The historical [overlay](overlay.csv) below instead applies arithmetic to prior trades and uses a different signal set.

The [output](controls.csv) counts actual reduced buys in `halved`. The `paused` and `halted` columns count otherwise admissible signals blocked by the extra rules. The Python check recomputes the running high, ATR, first recovery, eligibility, trade sizes, cooldown, streaks and drawdown from candles and realized exits. It checks every buy time and quantity, each fill fee and the ending balance. The market and year data are correlated. These counts are descriptive.

### Market versus limit orders

To isolate execution, disable the loss cooldown in **both** arms so earlier fills cannot change later signals. Both keep the ATR and room filters. Bid 0.20% below the signal close, equal to two nominal fees, and cancel after 30 one-minute bars. The engine sizes at the bid and charges 10 bp per fill even on resting orders. There is no maker rebate. Exposure still ends on the original stop, target or 360-bar timeout measured from entry.

[Execution results](execution.csv) compare all 1,031 timestamps. The limit arm improved the shared-date total in every block. Its net change of +2,662.63 USDT equals +2,534.27 on matched dates minus −128.37 from missed market trades. The identity uses unrounded values. Average loss per completed trade increased from 5.22 to 5.58 USDT. A bid fills selectively after a decline. This comparison includes different fill times, quantities and subsequent exit paths. Minute candles cannot show queue priority. All 15 limit runs lost money.

The [README](README.md#reproduce) gives the commands. Inspect `../execution/BTC/2025/brake/session-repair/orders.csv` for actual plugin orders or the adjacent `limit` run for cancellations. The CLI validates the submitted document without plugins. Only the optional brake arm needs the plugin built.

## Original experiments

All earlier experiments below use [baseline.json](baseline.json).

### Does the number of closes matter?

[All 240 engine runs](grid.csv) combine four drop thresholds (0.2–0.5%, step 0.1), one through five closes, three stops (0.4%, 0.6%, 0.8%) and a target twice the stop distance. Each setting runs separately in 2022, 2023, 2024 and 2025. An independent candle scan verifies the first entry time on each eligible day for every setting. Closed positions, signed fills, commissions and final cash must reconcile. Earlier 2024 and 2025 runs informed the research question.

![Grid of mean annual net results](heatmap.svg)

[Rolling comparison](folds.csv) uses only the preceding two calendar years. Rank by the sum of net P&L, breaking ties by the smaller worst annual drawdown, then lexicographically by drop, closes and stop. Replay the winner in the next block. Do not carry equity between years. The 2024–25 folds are retrospective. The final 2026 block was kept outside the grid. It was replayed for the selected rule and both fixed controls. All data are historical. There was no external preregistration or prospective trading.

### What did waiting change?

Pair by UTC entry date. The one-close rule can enter earlier, and either account may size differently after prior trades. On shared dates, subtract the one-close net from the three-close net. On dates skipped by waiting, subtract the one-close net from zero. Check that these two components sum to the change in annual P&L. Classifying a day as skipped uses the rest of its entry window. These dates cannot be identified at the first close without hindsight.

[Annual attribution](pairs.csv) · [All skipped dates](skipped.csv). The latter gives the one-close exit and the longest qualifying streak by bar 960 and by day end. The streak may start on the excursion bar. Values are individual net USDT outcomes at simulated fills.

![Contribution by entry date](attribution.svg)

Across the five blocks, 41 dates were skipped. All 41 first-close trades lost money, including 35 stops. On 31 dates the longest eligible streak was one close. On 15 dates a three-close streak eventually occurred after the cutoff. Avoided losses summed to 822.08 USDT, but the 1,185 common dates contributed −974.88. The net change was −152.80 USDT. The shared-date difference combines timing, execution, sizing and exits. It cannot be attributed solely to a worse entry price.

### Does avoiding volatile recoveries help?

[Market comparisons](markets.csv) use independent accounts, without pooling capital or compounding across years. Keep the same signal and cash limits. Fixed quantity ceilings are 0.05 BTC, 1 ETH or 20 SOL. These are simulation choices with unequal exposure. Compare rules **within** each asset and year. Use SIM ticks of 0.01 USDT for BTC and ETH and 0.0001 for SOL, a 0.000001 quantity step and a 0.000010 minimum. The model does not replicate exchange filter changes, order book depth or latency.

| Engine variant | Entry after the first qualifying recovery | Stop and target |
|---|---|---|
| plain | Original | 0.6% and 1.2% |
| veto | Require 0 < ATR(14) / close ≤ 0.0015 | Original |
| atr | Same veto | Four ATR from entry and twice the rounded stop distance |

Wilder ATR carries across UTC days within a block. Reject a signal during warm-up. The one-shot latch fires before the veto, so a rejected day gets no second chance. The 360-bar limit stays in place. The volatility threshold makes four times the signal ATR at most 0.6% of the signal close. This does not bound realized losses. The script independently recomputes every veto decision. SOL can produce sub-0.00000001 USDT fractions. Check the sum of reported position results against total P&L and separately check cumulative signed fill value less fees against the ending balance rounded to eight decimals.

The veto-only arm was added after inspecting initial ATR results to separate the two effects. It reduced drawdown and net loss in 14 of 15 asset-year comparisons. It also reduced trade count from 3,960 to 2,778. To check the effect of trading less, `vs_equal_count` subtracts the expected P&L of a uniformly drawn subset of the original trades of the same count. This uses original realized sizes and ignores path-dependent resizing. The veto beat that reference in 10 of 15 comparisons. Switching from fixed to ATR exits beat the veto alone on net P&L in only 5 of 15.

**Counterexample.** BTC 2025 drawdown increased from 1,487.80 to 1,610.87 USDT with the veto. It reached 1,777.91 with the ATR exit. All 45 runs lost money after fees. These are exploratory tests on correlated markets, with repeated use of the same dates. They do not establish a trading edge.

![Drawdown across markets and years](risk.svg)

### Account stress scenario

The [closed-trade scenario](overlay.csv) takes the veto run's realized trades in time order. Before each decision it uses only previously accepted trades. After three consecutive losses, skip the next two UTC dates and clear the loss counter. At 0.5% drawdown from the closed-equity high, halve subsequent net outcomes until recovery. At 1% stop taking trades through the end of the block. A loss can overshoot the threshold. The 2025 BTC scenario blocked 46 trades after the halt.

This is a Python sensitivity calculation on recorded net outcomes. The JSON document does not enforce the account scenario. There is no rematching, fee repricing or lot rounding here. Its closed-equity drawdown should not be compared directly with the engine's minute-by-minute drawdown.

## Reproducing the original experiments

Use the same pinned checkout and build described in the [README](README.md). Start at the repository root. The extended run produced roughly 20 GiB of local reports. Use a new relative output directory, allow extra space, and reduce `--jobs` to 1 when memory is tight. The archive cache can be reused. Only small tables and SVGs are tracked for these experiments.

```sh
entry=examples/community/gaoxiaolei-s59-session-repair
python3 -B "$entry/test_research.py"
python3 -B "$entry/research.py" --cache ../archive-cache --out ../extended --jobs 3
```

The script executes 283 distinct engine backtests. Five BTC baseline results are reused in the 45 market comparisons. It checks all six extended CSVs and four extended SVGs against the submitted outputs. For example, inspect `../extended/BTC/2026/veto-336/session-repair/result.json`. The three digits encode tenths of a percentage point of drop, closes and tenths of a percentage point of the baseline stop. The ATR arm overrides that stop.

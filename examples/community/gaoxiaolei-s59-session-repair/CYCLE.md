# Does a slower recovery pay for trading costs?

**Keep the original 1m default.** In previously unused 2018–19 history, the 15m rule doubled the number of trades relative to 1m with the same confirmations and account brake. Both lost money. The signal had a negative mean six-hour change after fees even before applying the engine's fill model.

[Fixed design](cycle-plan.md) · [Event estimates](cycle-events.csv) · [54 engine runs](cycle-runs.csv) · [Excluded dates](cycle-omitted.csv) · [Archive checksums](cycle.sha256)

## 1. Measure the recovery before applying filters

I used BTC, ETH and SOL in 2024 for development. The check uses BTC, ETH and LTC in 2018 and 2019. It adds a market and two earlier years. This is a retrospective historical check. The assets share market shocks. I recorded the design locally before computing results and restored the same design after a workspace restart. The record has no public timestamp.

For each UTC day, wait for a low at least 0.30% under the open and three consecutive closes above the open. The first such confirmation by 16:00 consumes the opportunity. Take every such event without a trend, liquidity, volatility or risk veto. For horizon H, measure 10,000 × (exit close / signal close − 1) less 10 bp on entry and 10 bp on the exit notional. The primary horizon is six hours. One hour is a diagnostic. This assumes trading at the closes, with no stops, extra slippage or account constraints.

| Six hours after confirmation | Events | Mean net, bp | 95% interval, bp | Matched events | Difference vs prior week, bp |
|---|---:|---:|---:|---:|---:|
| 2024 · 1m | 842 | −7.69 | [−18.42, +3.40] | 830 | −4.83 |
| 2024 · 15m | 734 | −18.67 | [−29.05, −5.98] | 725 | −13.10 |
| 2018–19 · 1m | 1,579 | −23.08 | [−37.37, −7.90] | 1,505 | +2.34 |
| 2018–19 · 15m | 1,319 | −27.89 | [−44.89, −9.40] | 1,250 | −5.63 |

![Six-hour net basis points and matched differences](cycle.svg)

The comparison uses the same asset, weekday and time exactly seven calendar days earlier, regardless of signal. It excludes missing counterparts and never crosses a year boundary. Both differences in the earlier years have intervals spanning zero. I find no reliable positive edge over that simple comparison. It does not control for all market conditions.

Intervals use 5,000 draws with replacement of whole calendar months, seed 2718. Each draw keeps all markets in a given month together and divides the pooled sum by the pooled count. There are only 12 or 24 months per sample. Results can depend on which years were available.

## 2. Hold risk rules constant across clocks

The Bytex replays below include exits and actual simulated commissions. Both confirmation variants require the hourly mean close above the daily mean and current base volume above its hourly mean. The brake changes order size before submission or prevents an entry. See [the account rules](README.md#closed-equity-brake).

| Six 2018–19 blocks | Trades | Fees | Fees / trade | Net USDT | Net / trade | Worst block drawdown | Positive blocks |
|---|---:|---:|---:|---:|---:|---:|---:|
| Default 1m | 278 | 324.71 | 1.17 | −550.12 | −1.98 | 227.81 | 0 |
| Both 1m | 58 | 55.05 | 0.95 | −79.24 | −1.37 | 48.71 | 1 |
| Both 1m + brake | 58 | 55.05 | 0.95 | −79.24 | −1.37 | 48.71 | 1 |
| Both 15m | 117 | 148.06 | 1.27 | −347.18 | −2.97 | 200.99 | 1 |
| Both 15m + brake | 116 | 145.70 | 1.26 | −358.93 | −3.09 | 208.47 | 1 |
| Both 15m + brake, double fee | 116 | 291.39 | 2.51 | −504.63 | −4.35 | 277.68 | 0 |

All amounts are USDT. Each asset-year starts flat with 100,000 USDT. Totals add separate runs without compounding. A trade is a closed position. The table reports the largest absolute block drawdown. The default excludes the two new confirmations and brake. Only the last row charges 20 bp per fill. All other rows charge 10 bp per fill.

**Fewer bars did not mean less turnover.** Comparing the two rows with both filters and the brake, 15m increased buy turnover from 27,539.57 to 72,954.47 USDT. The gap between simulated buy fills and signal closes rose from 3.73 to 19.51 bp of buy turnover. This gap is already in P&L. It is an effect of the simulated bar fill model and trade selection, not measured live slippage. Even adding all commissions back to the 15m combined result leaves a gross loss of 213.24 USDT.

The candidate's month-bootstrap interval for mean net USDT per trade is [−4.23, −1.87]. Only ETH 2018 was positive (+0.49 USDT). The combined rule passed the minimum sample size but missed the profit, breadth, uncertainty, fee, per-trade and drawdown requirements. No parameter was refitted and no other variant was eligible to replace the default.

## 3. What did the brake actually do?

On development data, the 15m pause avoided a 23.78 USDT loss on ETH on 13 May 2024. It reduced the 15m loss from 522.35 to 498.57 USDT. The comparable 1m combined result was −329.79 USDT on 43 trades. On the held-out history, the 15m pause instead missed a profitable LTC entry on 4 November 2019 (+11.76 USDT). All other 15m base-fee positions matched. Neither 1m block set had an extra intervention. The historical runs did not trigger half sizing or the 1% halt.

A separate [synthetic 125-day stop sequence](test_cycle.py) exercises the full 15m chain with both confirmations and the C# node. It expects 38 closed positions, 25 half-sized orders, 12 pauses and 36 signals blocked by the halt after ordinary cooldown. These are software checks only.

## Reproduce

Start with a clean [pinned engine checkout and the entry directory](README.md#reproduce). Use Python 3.10+, .NET 10 and fresh output paths. The downloads use Binance's public monthly spot archives. Put any predownloaded ZIPs in the cache under the study root. The scripts verify all 108 checksums, using [the existing manifest](archives.sha256) for 2024. No keys or trading account are used.

```sh
set -e
entry=examples/community/gaoxiaolei-s59-session-repair
dotnet build -c Release -m:1
dotnet test "$entry/Brake.Tests" -c Release -m:1
python3 -B -m unittest discover -s "$entry"
python3 -B "$entry/test_cycle.py" --stress ../cycle-stop-test
for sample in dev test; do
    for phase in events engine verify; do
        python3 -B "$entry/cycle.py" "$phase" "$sample" --root ../cycle-work --jobs 2
    done
done
```

The generated 15m document, configuration and order records for each block are under `../cycle-work/test/<asset>/<year>/slow_brake.json`, `slow_brake-config.json` and `slow_brake/session-repair/`. The plugin loader uses the Release build. The scripts validate each document, reconstruct signal times and quantities independently, reconcile fills, cash and fees, and compare all reported rows with the shipped tables.

- Drop UTC days with missing, truncated or misaligned minutes. This removes 16 dates per asset in the earlier history and none in 2024. The study assumes the omission calendar is known. Rolling windows continue across gaps in observed bars and reset with account state each January. The exact-week control never bridges a missing comparison date.
- Aggregate consecutive groups of 15 closed minutes within each UTC date. At 15m the three closes span 45 minutes, the entry cutoff is bar 64, the timeout is 24 bars and the cooldown is 96 bars. The trend uses 4 and 96 closes. Volume uses four bars including the signal. Wilder ATR keeps 14 bars and its threshold scales from 0.15% to 0.581%. This compares two complete trading rules, so the difference cannot be attributed to bar length alone.
- Stop and target stay at 0.6% and 1.2%. The price-room check is 25 bp. Use at most 5% of free quote balance and 5,000 USDT. Quantity caps are 0.05 BTC, 1 ETH, 20 SOL and 20 LTC. The simulated price tick is 0.01 for BTC and 2024 ETH, 0.0001 otherwise. Quantity step is 0.000001.

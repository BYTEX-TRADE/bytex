# Do trend and volume improve the first recovery?

**Decision: retain the reference.** The two checks improved average net P&L per closed position in four of six unseen blocks. They still lost 210.39 USDT in aggregate and only three blocks made money. The [fixed test plan](signal-plan.md) required a positive total and at least four profitable blocks. The [combined document](confirmed.json) runs independently on the stock engine.

## What the filters see

On the third qualifying close, consume the day's opportunity before evaluating the new checks. Keep the default ATR veto, 25 bp room test, 1,440-bar cooldown, caps, stop, target and time exit. Reject a cold window or an exact tie. A later improvement cannot reactivate the signal.

- **Trend** requires the latest 60 completed closes to average above the latest 1,440. Both windows end at the same decision close. These are one hour and one day of observed minute bars.
- **Volume** requires the decision candle's base volume to exceed the 60-bar mean including itself. A positive volume z-score implements this test. The sign is the same as comparing with the preceding 59 bars. A constant series fails.
- **Both** requires both checks on that same candle. Only this combination was eligible for promotion. The separate filters measure contributions without choosing a winner from the test data.

## Independent historical check

[Full table](confirmation.csv) · [Excluded dates](omitted.csv) · [New archive checksums](holdout.sha256)

The old study used 2022 through November 2026. The earlier 2020 and 2021 tapes had not been used to develop this entry. BNB also tests a new asset. The time blocks do not overlap the old data, but the three assets can react to the same events. This is a retrospective holdout. No future period was available.

| 2020–21, six blocks | Trades | Gross USDT | Fees USDT | Net USDT | Net per trade | Positive blocks |
|---|---:|---:|---:|---:|---:|---:|
| Reference | 267 | −213.35 | 804.35 | −1,017.70 | −3.812 | 0 |
| Trend | 167 | −235.44 | 485.49 | −720.93 | −4.317 | 0 |
| Volume | 139 | +91.11 | 424.04 | −332.93 | −2.395 | 0 |
| Both | 88 | +38.11 | 248.49 | −210.39 | −2.391 | 3 |
| Both, double fees | 88 | +38.03 | 496.94 | −458.90 | −5.215 | 0 |

![Per-trade results on previously unseen years](confirmation.svg)

**Costs still dominate.** Of the 807.31 USDT improvement, 555.85 came from lower fees and 251.46 from better gross results. At these fills, the combined rule could cover about 1.53 bp per side (gross divided by total turnover). The simulated venue charges 10 bp. Doubling fees reruns order sizing and loss-dependent cooldown. Each block starts flat with 100,000 USDT. Totals are sums without compounding.

**The extra trend test had little incremental benefit per trade.** Volume alone improved net per trade over the reference in five of six blocks. Adding trend reduced the number of completed trades from 139 to 88 with a difference of less than one cent in pooled net per trade. Maximum drawdown with both checks fell in all six blocks. The worst block drawdown was 180.47 USDT versus 392.25 for the reference. BTC in 2021 and ETH in 2021 still lost 85.18 and 117.56 USDT respectively.

## Check against previously examined periods

The older study covers BTC, ETH and SOL from January 2022 through November 2026. All 15 reference runs reproduced the previous [control table](controls.csv). Results below use the same fixed rules as the earlier, unseen blocks.

| 15 seen blocks | Trades | Net USDT | Net per trade | Worst block drawdown, USDT |
|---|---:|---:|---:|---:|
| Reference | 957 | −4,918.10 | −5.139 | 737.38 |
| Trend | 398 | −1,728.63 | −4.343 | 376.53 |
| Volume | 428 | −2,284.94 | −5.339 | 457.86 |
| Both | 184 | −1,109.27 | −6.029 | 246.33 |
| Both, double fees | 184 | −1,994.35 | −10.839 | 354.76 |

The combined rule reduced drawdown in all 15 blocks but improved net per trade in only six. The direction of the pooled per-trade change reverses between periods. The trend-only improvement here also reverses on the unseen years. Keeping the original reference avoids selecting a variant after seeing this disagreement.

## Verification and reproduction

Use the pinned checkout and sample catalog in the [README](README.md#reproduce). Run these commands at the repository root with fresh output directories. No plugin is needed except for the final optional example.

```sh
entry=examples/community/gaoxiaolei-s59-session-repair
cli=src/Bytex.Cli/bin/Release/net10.0/bytex.dll
dotnet "$cli" documents validate --document "$entry/confirmed.json" --catalog ./session-catalog
dotnet "$cli" backtest --config "$entry/backtest-confirmed.json" --output ../confirmed-sample
python3 -B "$entry/test_confirmation.py"
python3 -B "$entry/check_timing.py" --out ../timing
python3 -B "$entry/confirmation.py" --cache ../archive-cache --out ../confirmation --jobs 2

# Optional sample with the account brake between the signal and order
dotnet build -c Release "$entry/Brake" -m:1
python3 -B "$entry/confirmation.py" --sample --brake --out ../confirmed-brake
```

The historical command checks the [original 177 archives](archives.sha256) and 72 additional Binance Vision monthly archives. It creates 105 runs and reproduces two CSV files and one SVG. Allow roughly 10 GiB of free space for local reports. Inspect `../confirmation/BNB/2021/both/session-repair/orders.csv` alongside the reference, trend, volume and stress directories.

- Minute timestamps use the exclusive close. Discard any date with missing or truncated minutes. Do not synthesize candles. Indicator windows continue across omitted dates. All windows, positions and balances reset each January. In the holdout the simulated price tick is 0.01 for BTC and 0.0001 for ETH and BNB. Quantity step is 0.000001. Fixed caps are 0.05 BTC, 1 ETH and 10 BNB, subject to the existing cash and notional caps. These are simulation settings.
- Independent rolling sums reproduce both comparisons without using the engine's indicators. The audit checks every buy time and quantity, commissions, cash and positions, and matches all 15 previously published default runs. The same-count column subtracts the original block's average net trade times the new count from the new net. It does not reconstruct path-dependent sizing.
- The [timing fixture](check_timing.py) places a volume spike one minute too late, then gives high volume in a falling trend. Neither admits a trade. Two tapes share the last recovery but have different prices immediately afterward. Both enter on the same bar and exit in opposite directions.

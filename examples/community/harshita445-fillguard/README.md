# FillGuard: completed-entry execution quality circuit breaker

**Engine 1.0.3; historical validation completed.** Tested on Windows x64, .NET SDK 10.0.405, Engine 1.0.3 commit 3019939dab7045b6fc9102ba1a93f1e6407f760e (and earlier 1.0.1). The full build and both validation scripts completed on the contributor machine.

FillGuard is a long-only simulated BTCUSDT strategy. A 10/30 EMA crossover supplies identical entry/exit signals across the comparison modes. The original feature is an order-level execution-quality state machine: retain the original decision close, aggregate signed implementation shortfall across all partial fills weighted by BTC quantity, reject repeated TradeIds, and count two consecutive completed entries above 8 bps. Block new entries for 120 bars, then try a 25%-size recovery probe at the next otherwise eligible crossover. A probe above threshold or with no fill renews the cooldown; a healthy probe reopens normal sizing. Reduce-only exits are independent of the entry filter. An optional native simulator reference is measured separately, with explicit coverage.

## Experiment

Normal and stress data use identical synthetic opens and closes from official TestData.RandomWalkBars, 5,000 one-minute candles, seeds 7, 19, and 41. Stress multiplies the excess wick length by 12 on alternating fixed 500-bar blocks, retaining the other fields. This deliberately challenges the candle-close execution model; no live market-data claims. Entry size 0.5 BTC, starting 1,000,000 USDT and 10 BTC, instrument's 0.1% maker/taker fee, OHLC path, fillModelSeed 37, probSlippage 0. This version uses the engine's default partial-fill participation model. No parameter optimization; 8 bps and 120 bars were chosen before runs. No guaranteed or demonstrated profitable strategy.

Compare the same signal with guard off, guard on, and a periodic control that admits every second eligible entry. The periodic control is not exposure-matched. A second post-hoc activity-matched control randomly selects the same number of eligible entries and quarter-size probes as the guard (using independently specified seeds 101, 202, 303) without observing future fill costs. It achieved identical traded BTC quantity in all nine comparisons.

| Stress seed | Baseline entry cost bps | Guard entry cost bps | Periodic entry cost bps | Baseline PnL USDT | Guard PnL USDT |
|---|---:|---:|---:|---:|---:|
| 7 | 12.34 | 10.06 | 11.84 | -8097.70 | -4832.53 |
| 19 | 15.70 | 14.28 | 15.05 | -7451.83 | -2246.23 |
| 41 | 12.39 | 8.45 | 11.50 | -11558.62 | -7309.25 |

Normal runs produced the same entries and PnL with guard enabled/disabled on all three seeds. All 27 runs finished; all positions closed at end. The three stressed guard runs blocked 72 entries and attempted 35 probes. The primary metric is signed USDT entry cost divided by summed decision-price entry notional, multiplied by 10,000. It includes timing effects and does **not** mean pure exchange spread. Native coverage is partial; see metrics. All three stressed runs still lost money.


| Stress seed | Guard cost bps | Mean of 3 activity-matched controls bps | Guard lower than individual controls |
|---|---:|---:|---:|
| 7 | 10.0628 | 11.5044 | 3/3 |
| 19 | 14.2839 | 15.0681 | 1/3 |
| 41 | 8.4474 | 12.2565 | 3/3 |

Thus lower average normalized cost on all three tested stress paths; 7/9 individual comparisons. Matched controls use the guard's observed activity counts only, not the guard's fill outcomes. They are retrospective diagnostic controls, not an independent trading signal or prospective benchmark. Guard PnL does not beat every matched or periodic control.
The result.json is the unmodified Engine 1.0.3 result for seed 7 stress guard (SHA-256 8C51756D181D2FDF9A67F67F7CDB5929B60CFD2D257A4BF03B3C02E0FAAA36F0). The deterministic input generator and seed are recorded above. Engine commit: 3019939dab7045b6fc9102ba1a93f1e6407f760e.

## Fresh synthetic holdout (Engine 1.0.3)

The fixed parameters were retained for three additional seeds (101, 211, 307). Each seed ran baseline and guard on normal bars, stressed bars, stressed bars with 2% bar-volume participation, and stressed bars with `probSlippage=1`. Nine more retrospective activity-matched controls were run on the stressed paths (33 additional actual CLI backtests, 60 total). The original market paths were not used to choose new parameters.

| New stress seed | Baseline cost bps | Guard cost bps | Reduction | Mean of 3 matched controls bps |
|---|---:|---:|---:|---:|
| 101 | 12.2783 | 7.9740 | 35.1% | 12.0279 |
| 211 | 16.4364 | 7.9421 | 51.7% | 17.5168 |
| 307 | 15.3860 | 11.1285 | 27.7% | 14.2614 |

The guard reduced normalized entry cost versus all nine new matched controls; entry counts match exactly, and traded quantities match exactly on two paths and within 0.16% on seed 101. All three normal pairs match exactly. Low-liquidity guard cost was lower on each seed (4.3517 to 4.0859, 5.4349 to 5.2773, 4.6765 to 4.5031 bps), but the improvement was small. At `probSlippage=1`, stressed guard and baseline were identical across all three seeds, with zero native reference coverage; a separate QA reproduction indicates this setting may bypass the candle-close adjustment. This is an engine-model limitation, not evidence of robustness. All 33 runs report zero pending entry orders, but several runs have one open position at the end (including two low-liquidity guard runs). The three standard stressed guard runs finish flat. All three standard stressed guard runs have negative PnL; do not interpret execution-quality improvement as returns or live-trading performance.

Detailed 1.0.3 results are in `metrics-1.0.3.csv` and `holdout-metrics-1.0.3.csv`, including open positions. Both suites completed on 1.0.3 (60 actual backtests); the reported stressed metrics reproduced. Historical OHLCV validation and a separate counterfactual stress replay are described below.

## Reproduce on Windows PowerShell 5.1 or PowerShell 7

Run from a clean repository root. A portable SDK path is accepted.

    ./examples/community/harshita445-fillguard/validate.ps1 -Dotnet dotnet -Output fillguard-validation

    ./examples/community/harshita445-fillguard/validate.ps1 -Dotnet dotnet -Output fillguard-holdout -Holdout

The script builds the project and CLI, runs the nine self-checks, generates the six catalogs and 27 configurations, invokes the actual CLI for each, and summarizes logs. Use a fresh output directory. One run can instead be reproduced with:

    dotnet build examples/community/harshita445-fillguard
    dotnet run --project examples/community/harshita445-fillguard -- catalog ./fillguard-catalog-7-stress 7 stress
    mkdir ./fillguard-plugin
    Copy-Item examples/community/harshita445-fillguard/bin/Debug/net10.0/FillGuard.dll ./fillguard-plugin/
    dotnet run --project src/Bytex.Cli -- --plugins ./fillguard-plugin backtest --config examples/community/harshita445-fillguard/backtest.json --output ./fillguard-reports

The full MSBuild project and CLI builds were subsequently completed on Engine 1.0.3, followed by the two PowerShell validation suites.


## Real historical OHLCV validation (Engine 1.0.3)

Three fixed BTCUSDT Binance Spot one-minute archives (March, June and November 2024) were retrieved on the contributor machine. All archive SHA-256 checksums matched Binance's .CHECKSUM files. The first seven UTC days of each month (10,080 candles each) were run with all six modes, then all three complete months (131,040 unique candles / 91 days) were run with baseline and guard. There were no gaps or duplicates. Timestamp is the completed candle boundary (open + 60,000 ms). Original OHLCV values were kept, subject to the example instrument's price/size precision. The venue remains SIM and the execution and fees are modeled, not actual Binance fills. No source ZIP or raw CSV is redistributed.

| Full month | Candles | Baseline entry cost bps | Guard entry cost bps | Guard entries | Blocked | Baseline and guard PnL USDT |
|---|---:|---:|---:|---:|---:|---:|
| March | 44,640 | 1.0912 | 1.0912 | 871 | 0 | -64,085.56 |
| June | 43,200 | 0.4634 | 0.4634 | 847 | 0 | -62,051.35 |
| November | 43,200 | 0.8792 | 0.8792 | 795 | 0 | -68,500.51 |

The guard did **not** activate on unmodified historical data: 13 completed entries exceeded 8 bps (8, 2, and 3 by month), but none were consecutive. Seven-day baseline and guard fills, orders, positions, equity and accounts CSVs were byte-identical. All historical guard runs ended with no open positions or pending entry orders. These results are evidence of normal-condition noninterference, **not** a historical cost or profitability advantage. No thresholds were retuned after observing them.

### Historical-path counterfactual stress

A separate experiment retained the first seven days' recorded opens, closes and volumes, but multiplied the wick excess above/below the open-close range by 12 in alternating 500-bar blocks, using the same predefined construction as the synthetic stress tests. This is an artificial counterfactual, not actual exchange history or actual fill evidence. All six modes were evaluated per window (18 runs). Thresholds and all strategy settings remained unchanged.

| Window | Baseline cost bps | Guard cost bps | Mean activity-matched cost bps | Entries blocked | Probe attempts |
|---|---:|---:|---:|---:|---:|
| March | 6.1792 | 5.8095 | 6.1303 | 26 | 12 |
| June | 1.5451 | 1.5451 | 1.5451 | 0 | 0 |
| November | 4.1409 | 3.6763 | 4.2303 | 8 | 5 |

March and November reduced normalized cost by 5.98% and 11.22% compared with baseline. In the triggered windows, five of six individual matched controls had higher costs than the guard; March control 303 was better. June was a tie. Counts matched exactly; matched traded quantities were identical except November control 202 (81.125 BTC compared with guard 81.0862 BTC). Every run ended flat with no pending entries. All guarded stress runs had negative simulated PnL. The periodic control had less total loss in both active windows by trading considerably less; normalized execution cost is the stated primary outcome. The results support a bounded execution-quality demonstration, not a live-ready strategy.

### Reproduce the historical experiments

From a clean repository checkout at the recorded commit, run with PowerShell 5.1 or newer:

    ./examples/community/harshita445-fillguard/historical.ps1 -Dotnet dotnet
    ./examples/community/harshita445-fillguard/historical.ps1 -Dotnet dotnet -FullMonth -PairsOnly
    ./examples/community/harshita445-fillguard/historical.ps1 -Dotnet dotnet -StressWicks

Optional -ArchiveDirectory points to previously downloaded original ZIP and checksum files. The script downloads only the three public monthly archives, verifies SHA-256, validates contiguous timestamps and imports close-stamped bars into the SIM instrument from historical-instrument.txt (the official example definition). Each execution writes a fresh local output directory. The historical-*-manifest.csv files record exact source URLs, hashes and periods, and historical-*-metrics.csv files are the measured outputs. The 42 historical-related runs plus the 60 current-version synthetic runs total 102 actual Engine 1.0.3 backtests (excluding repeat/import smoke tests). The prior 1.0.1 synthetic runs are separate.

AI assistance was used for implementation, test automation and drafting; the contributor ran the latest verifier and historical-data acquisition locally. No real orders or funds were used.

## Competitive distinction and limitations

AlgoGuard #3770 uses a paced within-order execution schedule that cancels remaining slices when arrival slippage rises. FillGuard does not slice an entry or cancel a parent because of slippage: it evaluates completed entry orders, gates subsequent signals and tests recovery. TwinTape #6135 gates on reliability of a second market-data tape, not fills. These are related ideas, not proof of exhaustive originality or superior results. AlgoGuard has historical market evidence; this candidate now includes historical OHLCV simulations and controlled synthetic and counterfactual stress evidence. The 1.0.3 retest and constrained-liquidity experiments completed. The historical results demonstrate a conservative no-op in these unmodified market windows, and conditional mitigation under injected stress. No claim of historical return improvement, live execution performance, or guaranteed superiority is made.


# Evidence: the 43-trial tournament

Produced by [overfit-check](https://github.com/lavinialencar/overfit-check) from the 43 `result.json` files of the
pre-registered runs (`PREREGISTRATION.md`, `PREREGISTRATION-2.md` in that repository). Sharpe figures are annualised
over 365 days from daily marked-to-market equity, so they differ from the engine's own Sharpe.

The tournament was pre-registered and first run on engine 0.11.0. Engine 1.0.1 (commit `1aa9c57`) changed how a
candle-close market order fills: when slippage applies, the fill now moves halfway from the close toward the bar's high
for a buy or its low for a sell (1.0.1 changelog, "Simulator and reports"). Every trial was rerun on 1.0.1 with the same
grids, data, tests and pass rule. All 43 trials open and close the same number of positions on both versions, so only
the fill prices moved. The 1.0.1 run comes first. The original 0.11.0 record follows, unchanged.

## Engine 1.0.1

### Walk-forward by family (train 3 years, test 6 months, 12 folds)

| Family | Sharpe | CAGR | Max drawdown | Buy and hold, same windows: Sharpe / CAGR / drawdown | Family PBO |
|---|---|---|---|---|---|
| A, EMA trend | 0.49 | 12.4% | 55.4% | 0.50 / 13.0% / 76.6% | 0.32 |
| B, Donchian breakout | 0.11 | -1.2% | 60.8% | 0.50 / 13.0% / 76.6% | 0.30 |
| C, EMA trend with volatility brake | -0.12 | -10.6% | 74.4% | 0.50 / 13.0% / 76.6% | 0.01 |
| D, 52-week-high anchor (this entry) | 0.00 | -7.4% | 67.7% | 0.50 / 13.0% / 76.6% | 0.72 |
| Round 1 only, 31 trials pooled | 0.19 | 0.3% | 58.2% | 0.50 / 13.0% / 76.6% | 0.09 |
| All 43 trials pooled | 0.37 | 7.3% | 58.2% | 0.50 / 13.0% / 76.6% | 0.42 |

No family and no pooled selection beats buy and hold out of sample on 1.0.1. Families A and C trade often (median 288
and 378 positions per trial, against 6 for this entry), so they pay the halfway fill on every round trip. In family D's
last fold the pick is still `D_N2190_enterAt0.7_exitAt0.6`, the submitted trial, as the pre-registration requires; it
lost 28.6% in that fold's test window.

### Round 2 entry, checked by overfit-check: FAIL

This report pools all 43 trials, so its walk-forward section picks among every trial (Sharpe 0.37), not only
family D (0.00, table above).
Trial checked: `D_N2190_enterAt0.7_exitAt0.6`, one of **43** trials, 3255 daily returns.

| Check | Result |
|---|---|
| PBO below 0.5 | yes |
| Deflated Sharpe above 0.95 | no |
| Bootstrap 5th percentile of CAGR above zero | no |
| Walk-forward beats the benchmark on the same windows | no |

### Probability of backtest overfitting
CSCV over 16 blocks, 12,870 splits. PBO **0.42**: how often the trial that looked best in-sample landed in the bottom half out of sample. Mean Sharpe of that trial: 1.03 in-sample, 0.44 out of sample. It lost money out of sample in 19.5% of splits.

### Deflated Sharpe ratio
Sharpe 0.68. The best of 43 trials of pure noise would be expected to show 0.87. Probability the true Sharpe is above zero after that correction, skew 0.27 and kurtosis 12.5: **0.282**.

### Walk-forward
Train 1095 days, test the next 182, pick the best training Sharpe each time. Chained out-of-sample result: Sharpe **0.37**, CAGR 7.3%, max drawdown 58.2%.
Benchmark on the same windows: Sharpe 0.50.

| Fold | Picked | Train Sharpe | Test Sharpe | Test return |
|---|---|---|---|---|
| 1 | `B_n150_m40` | 1.39 | 0.09 | -5.7% |
| 2 | `A_n600` | 1.33 | 0.11 | -3.6% |
| 3 | `A_n300` | 1.52 | -1.11 | -12.2% |
| 4 | `B_n90_m10` | 0.99 | -2.80 | -18.7% |
| 5 | `A_n600` | 1.10 | 1.69 | 38.4% |
| 6 | `D_N1080_enterAt0.7_exitAt0.6` | 1.44 | 1.94 | 38.8% |
| 7 | `D_N1080_enterAt0.7_exitAt0.6` | 0.98 | 1.63 | 44.2% |
| 8 | `D_N1080_enterAt0.7_exitAt0.6` | 1.10 | 1.96 | 54.5% |
| 9 | `D_N1080_enterAt0.7_exitAt0.7` | 1.43 | 0.19 | -0.6% |
| 10 | `D_N1080_enterAt0.7_exitAt0.6` | 1.56 | -0.95 | -18.3% |
| 11 | `D_N1080_enterAt0.7_exitAt0.6` | 1.39 | -2.94 | -34.7% |
| 12 | `B_n150_m40` | 0.90 | 0.42 | 2.8% |

### Bootstrap (stationary, mean block 20 days, 5,000 draws, seed 7)
| Figure | 5th pct | Median | 95th pct |
|---|---|---|---|
| CAGR | -5.9% | 21.5% | 59.3% |
| Sharpe | 0.05 | 0.68 | 1.30 |
| Max drawdown | 43.2% | 62.1% | 85.0% |
Probability of a losing CAGR: 10.8%.

### Every trial
| Trial | Sharpe | CAGR | Max drawdown |
|---|---|---|---|
| `B_n150_m40` | 0.85 | 25.6% | 52.1% |
| `A_n600` | 0.83 | 29.4% | 44.2% |
| `D_N1080_enterAt0.7_exitAt0.6` | 0.77 | 28.0% | 61.8% |
| `D_N2190_enterAt0.8_exitAt0.7` | 0.74 | 22.9% | 59.5% |
| `A_n300` | 0.74 | 24.3% | 52.5% |
| `D_N1080_enterAt0.8_exitAt0.7` | 0.70 | 22.6% | 63.2% |
| `D_N2190_enterAt0.7_exitAt0.6` | 0.68 | 21.4% | 57.4% |
| `B_n55_m20` | 0.66 | 18.7% | 62.0% |
| `B_n150_m20` | 0.65 | 16.6% | 54.6% |
| `B_n55_m10` | 0.63 | 16.4% | 35.1% |
| `B_n90_m40` | 0.63 | 17.9% | 65.4% |
| `A_n400` | 0.62 | 18.8% | 59.0% |
| `B_n55_m40` | 0.61 | 17.6% | 70.6% |
| `D_N1080_enterAt0.7_exitAt0.7` | 0.60 | 18.1% | 66.7% |
| `A_n200` | 0.60 | 17.6% | 51.8% |
| `B_n90_m20` | 0.60 | 15.2% | 57.8% |
| `D_N1080_enterAt0.9_exitAt0.8` | 0.59 | 15.6% | 50.4% |
| `D_N1080_enterAt0.8_exitAt0.8` | 0.56 | 15.3% | 60.1% |
| `B_n150_m10` | 0.54 | 12.1% | 36.8% |
| `D_N2190_enterAt0.9_exitAt0.9` | 0.54 | 11.5% | 39.8% |
| `D_N2190_enterAt0.9_exitAt0.8` | 0.54 | 12.5% | 49.9% |
| `D_N1080_enterAt0.9_exitAt0.9` | 0.52 | 11.8% | 48.9% |
| `B_n90_m10` | 0.48 | 10.5% | 40.1% |
| `B_n20_m40` | 0.47 | 11.7% | 69.9% |
| `A_n150` | 0.47 | 11.5% | 56.3% |
| `D_N2190_enterAt0.8_exitAt0.8` | 0.45 | 10.3% | 64.1% |
| `D_N2190_enterAt0.7_exitAt0.7` | 0.41 | 8.6% | 69.1% |
| `B_n20_m20` | 0.39 | 8.0% | 67.6% |
| `C_n300_k2.5_L120` | 0.26 | 2.6% | 65.4% |
| `A_n100` | 0.22 | 0.5% | 72.3% |
| `C_n300_k2.0_L120` | 0.14 | -2.0% | 70.0% |
| `B_n20_m10` | 0.11 | -3.0% | 64.5% |
| `C_n200_k2.5_L120` | 0.11 | -3.5% | 65.0% |
| `C_n300_k1.5_L120` | 0.05 | -4.6% | 75.7% |
| `C_n200_k2.0_L120` | -0.01 | -7.6% | 71.9% |
| `C_n200_k1.5_L120` | -0.10 | -10.0% | 72.4% |
| `C_n100_k2.5_L120` | -0.17 | -13.6% | 81.9% |
| `C_n300_k1.0_L120` | -0.26 | -13.5% | 80.3% |
| `A_n50` | -0.30 | -20.0% | 91.4% |
| `C_n100_k2.0_L120` | -0.31 | -18.3% | 87.9% |
| `C_n100_k1.5_L120` | -0.39 | -19.8% | 88.1% |
| `C_n200_k1.0_L120` | -0.40 | -18.0% | 84.0% |
| `C_n100_k1.0_L120` | -0.68 | -26.6% | 94.5% |

## Original record: engine 0.11.0 (pre-registered run)

### Walk-forward by family (train 3 years, test 6 months, 12 folds)

| Family | Sharpe | CAGR | Max drawdown | Buy and hold, same windows: Sharpe / CAGR / drawdown | Family PBO |
|---|---|---|---|---|---|
| A, EMA trend | 0.80 | 26.7% | 39.1% | 0.50 / 13.0% / 76.6% | 0.73 |
| B, Donchian breakout | 0.38 | 7.1% | 43.1% | 0.50 / 13.0% / 76.6% | 0.31 |
| C, EMA trend with volatility brake | 0.50 | 12.2% | 41.2% | 0.50 / 13.0% / 76.6% | 0.32 |
| D, 52-week-high anchor (this entry) | 0.34 | 6.1% | 66.5% | 0.50 / 13.0% / 76.6% | 0.88 |
| All 43 trials pooled | 0.28 | 4.0% | 44.4% | 0.50 / 13.0% / 76.6% | 0.44 |

Pooling all 43 trials is what a researcher who simply kept the best backtest would do. Chosen that way, the
walk-forward Sharpe is 0.28: worse than holding bitcoin.

### Round 2 entry, checked by overfit-check: FAIL

This report pools all 43 trials, so its walk-forward section picks among every trial (Sharpe 0.28), not only
family D (0.34, table above).

Trial checked: `D_N2190_enterAt0.7_exitAt0.6`, one of **43** trials, 3255 daily returns.

| Check | Result |
|---|---|
| PBO below 0.5 | yes |
| Deflated Sharpe above 0.95 | no |
| Bootstrap 5th percentile of CAGR above zero | no |
| Walk-forward beats the benchmark on the same windows | no |

### Probability of backtest overfitting
CSCV over 16 blocks, 12,870 splits. PBO **0.44**: how often the trial that looked best in-sample landed in the bottom half out of sample. Mean Sharpe of that trial: 1.21 in-sample, 0.70 out of sample. It lost money out of sample in 8.2% of splits.

### Deflated Sharpe ratio
Sharpe 0.71. The best of 43 trials of pure noise would be expected to show 0.35. Probability the true Sharpe is above zero after that correction, skew 0.37 and kurtosis 12.0: **0.856**.

### Walk-forward
Train 1095 days, test the next 182, pick the best training Sharpe each time. Chained out-of-sample result: Sharpe **0.28**, CAGR 4.0%, max drawdown 44.4%.
Benchmark on the same windows: Sharpe 0.50.

| Fold | Picked | Train Sharpe | Test Sharpe | Test return |
|---|---|---|---|---|
| 1 | `B_n150_m20` | 1.71 | 0.39 | 3.2% |
| 2 | `B_n150_m10` | 1.71 | 0.31 | 2.4% |
| 3 | `A_n200` | 1.82 | -0.22 | -4.0% |
| 4 | `B_n90_m10` | 1.47 | -2.53 | -16.2% |
| 5 | `B_n55_m10` | 1.43 | 3.33 | 57.7% |
| 6 | `B_n55_m10` | 1.80 | 0.10 | 0.1% |
| 7 | `B_n55_m10` | 1.30 | 0.20 | 0.7% |
| 8 | `A_n200` | 1.31 | 1.01 | 17.1% |
| 9 | `D_N1080_enterAt0.7_exitAt0.7` | 1.45 | 0.34 | 2.6% |
| 10 | `D_N1080_enterAt0.7_exitAt0.6` | 1.56 | -0.95 | -18.3% |
| 11 | `B_n150_m40` | 1.50 | -0.94 | -8.8% |
| 12 | `B_n150_m40` | 1.03 | 0.60 | 4.3% |

### Bootstrap (stationary, mean block 20 days, 5,000 draws, seed 7)
| Figure | 5th pct | Median | 95th pct |
|---|---|---|---|
| CAGR | -4.2% | 23.0% | 60.7% |
| Sharpe | 0.09 | 0.71 | 1.33 |
| Max drawdown | 42.1% | 60.3% | 83.1% |
Probability of a losing CAGR: 8.9%.

### Every trial
| Trial | Sharpe | CAGR | Max drawdown |
|---|---|---|---|
| `A_n300` | 1.08 | 42.3% | 43.3% |
| `B_n55_m10` | 1.07 | 32.7% | 28.1% |
| `A_n600` | 1.05 | 40.9% | 36.2% |
| `B_n150_m40` | 1.04 | 33.5% | 44.5% |
| `A_n200` | 1.01 | 38.3% | 42.5% |
| `B_n55_m20` | 0.98 | 32.0% | 51.2% |
| `A_n150` | 0.94 | 35.1% | 45.3% |
| `B_n150_m10` | 0.93 | 23.8% | 24.3% |
| `B_n150_m20` | 0.93 | 26.1% | 45.5% |
| `A_n400` | 0.93 | 33.9% | 50.8% |
| `B_n90_m10` | 0.89 | 23.7% | 31.6% |
| `B_n90_m20` | 0.89 | 26.2% | 47.7% |
| `C_n300_k2.5_L120` | 0.87 | 29.3% | 43.8% |
| `D_N1080_enterAt0.9_exitAt0.9` | 0.86 | 22.7% | 39.6% |
| `B_n90_m40` | 0.85 | 27.0% | 58.6% |
| `B_n55_m40` | 0.85 | 28.6% | 63.7% |
| `D_N2190_enterAt0.9_exitAt0.9` | 0.84 | 19.9% | 33.8% |
| `A_n100` | 0.83 | 29.5% | 53.7% |
| `C_n300_k1.5_L120` | 0.83 | 26.2% | 41.2% |
| `D_N1080_enterAt0.7_exitAt0.6` | 0.81 | 30.2% | 58.5% |
| `C_n300_k2.0_L120` | 0.81 | 26.2% | 43.7% |
| `D_N2190_enterAt0.8_exitAt0.7` | 0.78 | 24.3% | 56.7% |
| `B_n20_m20` | 0.76 | 26.4% | 54.1% |
| `C_n200_k2.5_L120` | 0.75 | 24.0% | 41.9% |
| `D_N1080_enterAt0.8_exitAt0.7` | 0.75 | 24.9% | 60.2% |
| `D_N1080_enterAt0.8_exitAt0.8` | 0.74 | 23.3% | 50.3% |
| `C_n200_k1.5_L120` | 0.72 | 21.5% | 41.6% |
| `D_N1080_enterAt0.7_exitAt0.7` | 0.72 | 24.2% | 61.4% |
| `B_n20_m40` | 0.71 | 25.3% | 62.4% |
| `C_n200_k2.0_L120` | 0.71 | 21.9% | 44.2% |
| `D_N2190_enterAt0.7_exitAt0.6` | 0.71 | 23.0% | 56.5% |
| `C_n300_k1.0_L120` | 0.67 | 18.3% | 40.1% |
| `C_n100_k2.5_L120` | 0.66 | 19.9% | 47.5% |
| `D_N1080_enterAt0.9_exitAt0.8` | 0.65 | 17.7% | 46.0% |
| `B_n20_m10` | 0.64 | 18.5% | 49.1% |
| `D_N2190_enterAt0.8_exitAt0.8` | 0.62 | 16.6% | 55.3% |
| `C_n100_k1.5_L120` | 0.59 | 16.2% | 45.7% |
| `D_N2190_enterAt0.9_exitAt0.8` | 0.59 | 14.1% | 46.4% |
| `C_n100_k2.0_L120` | 0.58 | 16.3% | 50.1% |
| `A_n50` | 0.58 | 16.6% | 66.7% |
| `D_N2190_enterAt0.7_exitAt0.7` | 0.56 | 15.1% | 63.1% |
| `C_n200_k1.0_L120` | 0.55 | 13.9% | 42.5% |
| `C_n100_k1.0_L120` | 0.41 | 8.7% | 51.6% |

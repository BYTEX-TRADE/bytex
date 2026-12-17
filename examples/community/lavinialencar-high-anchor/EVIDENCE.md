# Evidence: the 43-trial tournament

Produced by [overfit-check](https://github.com/lavinialencar/overfit-check) from the 43 `result.json` files of the
pre-registered runs (`PREREGISTRATION.md`, `PREREGISTRATION-2.md` in that repository). Sharpe figures are annualised
over 365 days from daily marked-to-market equity, so they differ from the engine's own Sharpe.

## Walk-forward by family (train 3 years, test 6 months, 12 folds)

| Family | Sharpe | CAGR | Max drawdown | Buy and hold, same windows: Sharpe / CAGR / drawdown | Family PBO |
|---|---|---|---|---|---|
| A, EMA trend | 0.80 | 26.7% | 39.1% | 0.50 / 13.0% / 76.6% | 0.73 |
| B, Donchian breakout | 0.38 | 7.1% | 43.1% | 0.50 / 13.0% / 76.6% | 0.31 |
| C, EMA trend with volatility brake | 0.50 | 12.2% | 41.2% | 0.50 / 13.0% / 76.6% | 0.32 |
| D, 52-week-high anchor (this entry) | 0.34 | 6.1% | 66.5% | 0.50 / 13.0% / 76.6% | 0.88 |
| All 43 trials pooled | 0.28 | 4.0% | 44.4% | 0.50 / 13.0% / 76.6% | 0.44 |

Pooling all 43 trials is what a researcher who simply kept the best backtest would do. Chosen that way, the
walk-forward Sharpe is 0.28: worse than holding bitcoin.

## Round 2 entry, checked by overfit-check: FAIL

This report pools all 43 trials, so its walk-forward section picks among every trial (Sharpe 0.28), not only
family D (0.34, table above).

Trial checked: `D_N2190_enterAt0.7_exitAt0.6`, one of **43** trials, 3255 daily returns.

| Check | Result |
|---|---|
| PBO below 0.5 | yes |
| Deflated Sharpe above 0.95 | no |
| Bootstrap 5th percentile of CAGR above zero | no |
| Walk-forward beats the benchmark on the same windows | no |

## Probability of backtest overfitting
CSCV over 16 blocks, 12,870 splits. PBO **0.44**: how often the trial that looked best in-sample landed in the bottom half out of sample. Mean Sharpe of that trial: 1.21 in-sample, 0.70 out of sample. It lost money out of sample in 8.2% of splits.

## Deflated Sharpe ratio
Sharpe 0.71. The best of 43 trials of pure noise would be expected to show 0.35. Probability the true Sharpe is above zero after that correction, skew 0.37 and kurtosis 12.0: **0.856**.

## Walk-forward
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

## Bootstrap (stationary, mean block 20 days, 5,000 draws, seed 7)
| Figure | 5th pct | Median | 95th pct |
|---|---|---|---|
| CAGR | -4.2% | 23.0% | 60.7% |
| Sharpe | 0.09 | 0.71 | 1.33 |
| Max drawdown | 42.1% | 60.3% | 83.1% |
Probability of a losing CAGR: 8.9%.

## Every trial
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

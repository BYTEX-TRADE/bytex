# Parameter sensitivity — full window (2021-01-01 → 2026-12-25)

One parameter is changed at a time; everything else stays at the chosen values
(`fast 12, slow 72, trend 100, ADX 14/20, ATR 14, stop 2.5, trail 4, afterR 1, risk 1%`).
Each row is a separate backtest of `strategy.json` with `parameterOverrides`
set in the backtest payload, against the same catalog and dataset
(`data/okx_btc_usdt_4h.csv`, SHA-256 `202f2dc8105d3e009701e2aa7e344314e4047c0d5807adeaf2de1feac39fe132`).

| Change | Return | Max DD | Sharpe | Profit factor | Trades | Win rate |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **chosen (fast 12, slow 72, ADX 20, stop 2.5, trail 4, afterR 1)** | **+104.75%** | **10.29%** | **1.08** | **2.83** | **57** | **55.4%** |
| fast 8 | +89.63% | 8.90% | 0.99 | 2.56 | 55 | 47.3% |
| fast 16 | +75.57% | 11.90% | 0.89 | 2.55 | 51 | 50.0% |
| fast 20 | +65.16% | 14.43% | 0.81 | 2.27 | 53 | 46.2% |
| slow 48 | +59.60% | 10.19% | 0.80 | 2.23 | 58 | 48.3% |
| slow 60 | +89.51% | 11.21% | 0.98 | 2.59 | 55 | 52.7% |
| slow 96 | +94.41% | 14.82% | 0.99 | 2.66 | 57 | 48.2% |
| ADX floor 15 | +80.99% | 11.64% | 0.89 | 1.99 | 74 | 47.9% |
| ADX floor 18 | +89.33% | 10.29% | 0.95 | 2.22 | 66 | 49.2% |
| ADX floor 22 | +53.96% | 10.91% | 0.80 | 2.42 | 42 | 51.2% |
| ADX floor 25 | +35.38% | 9.62% | 0.68 | 2.68 | 28 | 53.6% |
| stop 2.0 ATR | +126.38% | 10.53% | 1.04 | 2.81 | 59 | 48.3% |
| stop 3.0 ATR | +68.64% | 10.94% | 0.92 | 2.27 | 57 | 50.0% |
| trail 2.5 ATR | +68.20% | 8.65% | 0.96 | 2.37 | 57 | 55.4% |
| trail 3 ATR | +84.37% | 9.23% | 1.04 | 2.57 | 57 | 55.4% |
| trail 5 ATR | +81.27% | 11.60% | 0.87 | 2.48 | 57 | 42.9% |
| trail after 0.5R | +101.16% | 9.26% | 1.08 | 2.94 | 59 | 50.0% |
| trail after 1.5R | +80.64% | 13.13% | 0.94 | 2.28 | 56 | 47.3% |
| trail after 2R | +44.41% | 12.71% | 0.64 | 1.71 | 51 | 36.0% |
| trend EMA 80 | +97.60% | 10.52% | 1.01 | 2.57 | 60 | 52.5% |
| trend EMA 120 | +97.55% | 10.24% | 1.05 | 2.94 | 51 | 52.9% |

Reading: every neighbour of the chosen point is profitable after fees
(profit factor 1.71–2.94, max drawdown 8.65%–14.82%). The ADX floor is the
one parameter with a clear trade-off — raising it cuts both trades and return
while raising profit per trade — and 20 sits on the high side of that curve on
the in-sample half.

In-sample grid (2021-01-01 → 2024-07-01, used to pick the parameters) top rows
by return, for reference:

| fast / slow / ADX floor | Return | Max DD | Sharpe | Profit factor | Trades |
| --- | ---: | ---: | ---: | ---: | ---: |
| 8 / 72 / 18 | +46.4% | 6.9% | 1.15 | 2.80 | 40 |
| 8 / 72 / 20 | +41.3% | 7.5% | 1.09 | 3.08 | 33 |
| **12 / 72 / 20 (chosen)** | **+40.7%** | **8.6%** | **1.05** | **2.72** | **32** |
| 12 / 72 / 18 | +32.4% | 8.6% | 0.86 | 2.10 | 36 |
| 12 / 48 / 20 | +26.5% | 7.7% | 0.85 | 2.17 | 35 |

and the stop/trail grid inside 12 / 72 / 20 (in-sample), top rows by Sharpe:

| stop / trail / afterR | Return | Max DD | Sharpe | Profit factor | Trades |
| --- | ---: | ---: | ---: | ---: | ---: |
| **2.5 / 4 / 1 (chosen)** | **+72.2%** | **10.3%** | **1.30** | **3.84** | **32** |
| 2.5 / 4 / 1.5 | +66.1% | 13.1% | 1.21 | 3.38 | 32 |
| 2 / 4 / 1 | +77.9% | 10.2% | 1.19 | 3.40 | 33 |
| 2.5 / 3 / 1 | +54.7% | 9.2% | 1.19 | 3.20 | 32 |
| 3 / 4 / 1 | +52.1% | 10.9% | 1.19 | 3.16 | 32 |

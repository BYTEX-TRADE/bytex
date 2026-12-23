# Clean trend

A long-only BTCUSDT strategy on 4-hour bars that only buys a trend when the recent move has been *clean*: mostly one-directional, not a choppy drift that happens to end higher. "Clean" is measured with Kaufman's efficiency ratio, which the engine already computes under another name. The strategy is a version 2 strategy document; it needs no new code.

## The idea

An uptrend filter (close above a long EMA) lets through a lot of slow, noisy grinding, where a trend follower pays fees and stops for nothing. Kaufman's efficiency ratio separates the two cases:

```
ER(n) = (close[t] - close[t-n]) / sum over the last n bars of |close[i] - close[i-1]|
```

It is 1 when every bar moved the same way, and near 0 when the price went a long way to get nowhere.

The engine has no ER node, and it doesn't need one. Its Chande momentum oscillator keeps the sums of up moves and down moves over the window (`src/Bytex.Indicators/Momentum.cs`, `ChandeMomentumOscillator`) and reports `100 * (up - down) / (up + down)`:

- `up - down` is the sum of the bar-to-bar changes, which telescopes to `close[t] - close[t-n]`;
- `up + down` is the sum of their absolute values.

So `ind.cmo` with period n **is** the signed efficiency ratio, times 100. An entry threshold of 30 means ER above 0.30.

## Rules

| | |
| --- | --- |
| Market | Binance spot BTCUSDT, 4-hour bars, long only, cash account |
| Entry | at a bar close, when close > EMA(200) **and** CMO(20) > 30 (ER > 0.30), while flat; market order |
| Size | risk-percent sizing: a stop-out costs 1% of the balance, capped at 95% of free USDT |
| Stop | close minus 3 x ATR(14) at entry, placed at the venue by `risk.exit` |
| Trail | once the trade is 1R in profit, the stop trails 3 x ATR behind price |
| Exit | the stop, or a close when CMO(20) falls below 0 (the 20-bar move is net down) |

All of these are parameters of `strategy.json` (`trendPeriod`, `erPeriod`, `erEntry`, `erExit`, `atrMult`, `riskPct`). `erEntry = -100` switches the efficiency gate off, which is how the comparison below is run.

## Reproduce

From the repository root, with the .NET 10 SDK:

```bash
# 1. data: downloads 84 monthly files from data.binance.vision, checks each against
#    Binance's published SHA-256, builds ./data/clean-trend/catalog (git-ignored)
bash examples/community/investorquab-clean-trend/prepare-data.sh

# 2. the document
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/investorquab-clean-trend/strategy.json --catalog data/clean-trend/catalog

# 3. the reported run (2023-2025), then the two comparisons
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/investorquab-clean-trend/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/investorquab-clean-trend/backtest-insample.json
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/investorquab-clean-trend/backtest-gate-off.json
```

Reports go to `data/clean-trend/reports/<run-id>/`. The data the runs read:

- Source: Binance public spot klines, `data/spot/monthly/klines/BTCUSDT/4h/`, 2019-01 to 2025-12.
- 15,337 bars, from the bar closing 2019-01-01 04:00 UTC to the one closing 2026-01-01 00:00 UTC. Binance's own data has four short gaps in 2019-2020.
- The merged CSV the script writes has SHA-256 `a28c17ade2a722b804e730b9707e0d2ed3329bcd61b9f2ca9adc43f5f4b06790`.

Bars are stamped at their close (the engine's default for time bars). The instrument definition, `btcusdt-binance.json`, uses Binance's BTCUSDT spot filters: tick 0.01, step 0.00001, minimum notional 5 USDT, maker and taker fee 0.1%.

Engine: commit `1aa9c579` (Release BYTEX Engine 1.0.1). Two runs of `backtest.json` produce identical `result.json` files apart from the wall-clock fields (`runStarted`, `runFinished`, `elapsedSeconds`).

## Result: `backtest.json`, 2023-01-01 to 2026-01-01

Figures from `result.json`, in USDT, from a start of 100,000 USDT:

| | |
| --- | --- |
| Ending balance | 127,308.72 (+27.31%) |
| Max drawdown | 9,514.71 USDT (7.36%) |
| Closed positions | 81 (31 winners, 50 losers) |
| Average winner / loser | +2,163.47 / -795.18 |
| Profit factor | 1.69 |
| Commissions paid | 5,374.02 |
| Orders / fills | 215 / 162 |

Fills use the engine's bar model (`barExecution: ohlcPath`). A market buy at a bar close fills halfway from the close toward that bar's high (`docs/concepts/backtesting.md`, "A plain market order priced from the candle close"). That costs an average 0.21% per entry in this run, on top of the 0.1% fee.

## How the parameters were chosen

The data was split before anything was tuned:

- **2019-2022 (in-sample):** 36 combinations were run (trend EMA 50/100/200, ER window 10/20/40, entry threshold 20/30/40/50). All 36 ended positive. The chosen setting is EMA 200, window 20, entry 30. It sits in the middle of the flattest region: every entry threshold with EMA 200 and window 20 returned 24% to 34% with drawdown under 10%. It is not the best single cell; that one, at 35.0%, sits next to a drop at entry 40.
- **2023-2025 (out-of-sample):** run only after that choice was written down. The other 35 combinations are shown so the choice can be judged; 32 of 36 ended positive, and the four losers all use the 10-bar window.

| Run | Return | Max DD | Trades | PF |
| --- | ---: | ---: | ---: | ---: |
| Clean trend, 2019-2022 (`backtest-insample.json`) | +25.56% | 9.09% | 116 | 1.46 |
| Clean trend, 2023-2025 (`backtest.json`) | **+27.31%** | **7.36%** | 81 | 1.69 |
| Same rules with the ER gate off, 2023-2025 (`backtest-gate-off.json`) | +5.78% | 12.99% | 93 | 1.13 |
| Buy and hold BTC, 2023-2025 (close to close, no fees) | +430.1% | 34.4% | 1 | |
| Buy and hold BTC, 2019-2022 (close to close, no fees) | +347.9% | 77.0% | 1 | |

What this shows:

- **The efficiency gate is the part that works.** With it off, the same entries, exits and sizing make 5.78% with a deeper drawdown.
- **It does not compete with holding BTC on return.** It risks 1% per trade and is in the market about a quarter of the time. In a period when BTC rose fourfold, holding it did far better. The case for this strategy is a small, controlled drawdown, not the return.

<details><summary>In-sample sweep, 2019-2022 (chosen setting in bold)</summary>

| EMA | ER window | Entry | Return | Max DD | Trades | PF |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 50 | 10 | 20 | +5.0% | 17.8% | 278 | 1.05 |
| 50 | 10 | 30 | +0.8% | 15.0% | 260 | 1.01 |
| 50 | 10 | 40 | +5.9% | 16.8% | 227 | 1.07 |
| 50 | 10 | 50 | +4.0% | 15.2% | 198 | 1.05 |
| 50 | 20 | 20 | +25.8% | 13.8% | 180 | 1.30 |
| 50 | 20 | 30 | +10.7% | 17.0% | 148 | 1.14 |
| 50 | 20 | 40 | +13.0% | 12.6% | 113 | 1.22 |
| 50 | 20 | 50 | +18.8% | 9.6% | 76 | 1.50 |
| 50 | 40 | 20 | +29.9% | 11.5% | 96 | 1.55 |
| 50 | 40 | 30 | +30.0% | 9.3% | 63 | 1.78 |
| 50 | 40 | 40 | +12.5% | 9.7% | 42 | 1.42 |
| 50 | 40 | 50 | +3.4% | 4.9% | 19 | 1.34 |
| 100 | 10 | 20 | +15.8% | 11.8% | 244 | 1.17 |
| 100 | 10 | 30 | +8.0% | 11.0% | 233 | 1.09 |
| 100 | 10 | 40 | +10.6% | 13.0% | 203 | 1.13 |
| 100 | 10 | 50 | +9.6% | 11.2% | 176 | 1.14 |
| 100 | 20 | 20 | +29.4% | 10.7% | 163 | 1.37 |
| 100 | 20 | 30 | +14.0% | 15.1% | 136 | 1.20 |
| 100 | 20 | 40 | +15.2% | 10.8% | 105 | 1.27 |
| 100 | 20 | 50 | +18.3% | 9.6% | 75 | 1.49 |
| 100 | 40 | 20 | +28.8% | 12.1% | 95 | 1.52 |
| 100 | 40 | 30 | +30.0% | 9.3% | 63 | 1.78 |
| 100 | 40 | 40 | +12.5% | 9.7% | 42 | 1.42 |
| 100 | 40 | 50 | +3.4% | 4.9% | 19 | 1.34 |
| 200 | 10 | 20 | +10.8% | 10.8% | 229 | 1.13 |
| 200 | 10 | 30 | +8.1% | 10.8% | 208 | 1.10 |
| 200 | 10 | 40 | +11.7% | 11.2% | 178 | 1.17 |
| 200 | 10 | 50 | +10.5% | 9.3% | 154 | 1.19 |
| 200 | 20 | 20 | +34.4% | 9.0% | 142 | 1.53 |
| 200 | 20 | 30 | **+25.6%** | 9.1% | 116 | 1.46 |
| 200 | 20 | 40 | +24.0% | 8.0% | 90 | 1.53 |
| 200 | 20 | 50 | +25.0% | 6.6% | 65 | 1.83 |
| 200 | 40 | 20 | +35.0% | 9.9% | 88 | 1.70 |
| 200 | 40 | 30 | +33.9% | 6.5% | 58 | 1.99 |
| 200 | 40 | 40 | +13.9% | 9.7% | 41 | 1.48 |
| 200 | 40 | 50 | +3.4% | 4.9% | 19 | 1.34 |

</details>

<details><summary>Out-of-sample sweep, 2023-2025 (same grid, for judging the choice; not used to make it)</summary>

| EMA | ER window | Entry | Return | Max DD | Trades | PF |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 50 | 10 | 20 | +3.3% | 17.5% | 221 | 1.04 |
| 50 | 10 | 30 | +10.8% | 13.0% | 197 | 1.14 |
| 50 | 10 | 40 | +13.5% | 12.1% | 177 | 1.18 |
| 50 | 10 | 50 | +16.8% | 10.1% | 148 | 1.26 |
| 50 | 20 | 20 | +28.3% | 12.6% | 133 | 1.41 |
| 50 | 20 | 30 | +36.3% | 6.6% | 97 | 1.67 |
| 50 | 20 | 40 | +34.3% | 8.0% | 81 | 1.74 |
| 50 | 20 | 50 | +24.9% | 9.4% | 58 | 1.75 |
| 50 | 40 | 20 | +34.5% | 6.8% | 71 | 1.78 |
| 50 | 40 | 30 | +25.5% | 6.7% | 45 | 1.79 |
| 50 | 40 | 40 | +30.2% | 6.7% | 27 | 2.68 |
| 50 | 40 | 50 | +23.4% | 2.8% | 15 | 5.69 |
| 100 | 10 | 20 | -8.5% | 19.4% | 207 | 0.90 |
| 100 | 10 | 30 | -2.0% | 12.1% | 183 | 0.98 |
| 100 | 10 | 40 | -0.9% | 12.4% | 164 | 1.00 |
| 100 | 10 | 50 | +3.4% | 10.2% | 137 | 1.06 |
| 100 | 20 | 20 | +13.9% | 11.6% | 124 | 1.23 |
| 100 | 20 | 30 | +20.9% | 7.0% | 93 | 1.44 |
| 100 | 20 | 40 | +20.4% | 7.8% | 76 | 1.53 |
| 100 | 20 | 50 | +15.5% | 8.5% | 54 | 1.58 |
| 100 | 40 | 20 | +13.3% | 6.3% | 70 | 1.36 |
| 100 | 40 | 30 | +5.5% | 6.7% | 45 | 1.20 |
| 100 | 40 | 40 | +10.5% | 6.7% | 27 | 1.69 |
| 100 | 40 | 50 | +12.3% | 2.6% | 15 | 3.72 |
| 200 | 10 | 20 | -5.8% | 17.6% | 194 | 0.92 |
| 200 | 10 | 30 | +0.2% | 11.4% | 170 | 1.00 |
| 200 | 10 | 40 | +2.7% | 11.7% | 150 | 1.05 |
| 200 | 10 | 50 | +5.7% | 10.1% | 124 | 1.12 |
| 200 | 20 | 20 | +22.3% | 10.7% | 111 | 1.43 |
| 200 | 20 | 30 | **+27.3%** | 7.4% | 81 | 1.69 |
| 200 | 20 | 40 | +24.6% | 8.0% | 67 | 1.72 |
| 200 | 20 | 50 | +18.1% | 7.9% | 48 | 1.75 |
| 200 | 40 | 20 | +16.0% | 5.6% | 61 | 1.52 |
| 200 | 40 | 30 | +5.6% | 5.7% | 42 | 1.22 |
| 200 | 40 | 40 | +8.8% | 6.7% | 26 | 1.59 |
| 200 | 40 | 50 | +10.6% | 2.6% | 14 | 3.37 |

</details>

Each sweep cell is `backtest-insample.json` or `backtest.json` with `parameterOverrides` set to `trendPeriod`, `erPeriod` and `erEntry`.

## Limits

- A backtest on one market over seven years, with an engine-modelled fill. It says nothing about live profitability.
- Spot, long only: in a falling market it stays flat rather than making money.
- Results depend on the 0.1% fee. A trader on a lower fee tier pays less; the numbers above don't assume that.
- Two sweeps over 36 cells each is still a search. The out-of-sample period is the only part not used to choose the setting.

# Volume thrust

This is a long-only BTCUSDT strategy on 4-hour bars. It buys a bar that closes unusually far above its recent average on unusually heavy volume, while the long-term trend is rising, and then holds for about five days. Both "unusually" tests use the engine's z-score node, one on the close and one on the volume. The strategy is a version 2 strategy document and needs no new code.

## The idea

A 4-hour bar that closes two standard deviations above its 20-bar mean is a strong move, but strong moves are common in BTC and many of them fade. The question is which ones carry on. This strategy's answer is volume. A move that comes with far more volume than usual means real buying arrived, so it tends to continue. The same move on ordinary volume often does not.

```
price thrust:  z(close, 20)  = (close - mean of the last 20 closes) / their standard deviation  > 2
volume thrust: z(volume, 50) = (volume - mean of the last 50 volumes) / their standard deviation > 1.5
trend:         EMA(200) is higher than it was 20 bars ago
```

The idea came from a failed experiment. The first version did the opposite and bought heavy-volume *sell-offs* in an uptrend, expecting capitulation to mark the low. On 2019–2022 it lost money in all 24 settings I tried, with profit factors from 0.15 to 0.42. Heavy-volume moves on this market tended to continue, not reverse, so this strategy trades them in the direction they move.

## Rules

| | |
| --- | --- |
| Market | Binance spot BTCUSDT, 4-hour bars, long only, cash account |
| Entry | at a bar close, while flat: z(close, 20) > 2 **and** z(volume, 50) > 1.5 **and** EMA(200) has risen over the last 20 bars; market order |
| Size | risk-percent sizing: a stop-out costs 1% of the balance, capped at 95% of free USDT |
| Stop | close minus 3 x ATR(14) at entry, placed at the venue by `risk.exit` |
| Target | 4R above the entry (a limit order placed by `risk.exit`) |
| Time stop | the position is closed at market after 30 bars (5 days) if neither the stop nor the target has been hit |

Each of these is a parameter in `strategy.json`: `trendPeriod`, `trendSlopeBars`, `minTrendSlope`, `volPeriod`, `volZ`, `pricePeriod`, `priceZ`, `atrMult`, `targetR`, `maxBars` and `riskPct`. Two settings switch a filter off for the comparisons below: `volZ = -10` turns off the volume filter, and `minTrendSlope = -1000000` turns off the trend filter.

## Reproduce

From the repository root, with the .NET 10 SDK:

```bash
# 1. data: downloads 84 monthly files from data.binance.vision, checks each against
#    Binance's published SHA-256, builds ./data/volume-thrust/catalog (git-ignored)
bash examples/community/investorquab-volume-thrust/prepare-data.sh

# 2. the document
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/investorquab-volume-thrust/strategy.json --catalog data/volume-thrust/catalog

# 3. the reported run (2023-2025), then the in-sample run and the two comparisons
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/investorquab-volume-thrust/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/investorquab-volume-thrust/backtest-insample.json
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/investorquab-volume-thrust/backtest-volume-off.json
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/investorquab-volume-thrust/backtest-trend-off.json
```

Reports are written to `data/volume-thrust/reports/<run-id>/`. The runs read this data:

- Source: Binance public spot klines, `data/spot/monthly/klines/BTCUSDT/4h/`, 2019-01 to 2025-12.
- 15,337 bars, from the bar closing 2019-01-01 04:00 UTC to the one closing 2026-01-01 00:00 UTC. Binance's own data has four short gaps in 2019–2020.
- The merged CSV the script writes has SHA-256 `a28c17ade2a722b804e730b9707e0d2ed3329bcd61b9f2ca9adc43f5f4b06790`.

Bars are stamped at their close, which is the engine's default for time bars. The instrument definition, `btcusdt-binance.json`, uses Binance's BTCUSDT spot filters: tick 0.01, step 0.00001, minimum notional 5 USDT, and a maker and taker fee of 0.1%.

Engine: commit `1aa9c579` (Release BYTEX Engine 1.0.1). Two runs of `backtest.json` produce identical `result.json` files apart from the wall-clock fields (`runStarted`, `runFinished`, `elapsedSeconds`).

## Result: `backtest.json`, 2023-01-01 to 2026-01-01

Figures from `result.json`, in USDT, from a start of 100,000 USDT:

| | |
| --- | --- |
| Ending balance | 118,071.32 (+18.07%) |
| Max drawdown | 6,055.05 USDT (5.64%) |
| Closed positions | 44 (20 winners, 24 losers) |
| Average winner / loser | +2,055.88 / -960.26 |
| Profit factor | 1.78 |
| Commissions paid | 2,831.94 |
| Exits | 26 by the 30-bar time stop, 16 by the stop, 2 at the 4R target |
| Time in the market | about 16% (average holding time 24 bars) |

Fills use the engine's bar model (`barExecution: ohlcPath`). A market buy at a bar close fills halfway from the close toward that bar's high (see "A plain market order priced from the candle close" in `docs/concepts/backtesting.md`). Thrust bars tend to have long ranges, so this fill cost is real. It is included in every figure here, on top of the 0.1% fee.

## How the parameters were chosen

I split the data before tuning anything:

- **2019–2022 (in-sample):** I ran 30 combinations: volume z off, 0, 1, 1.5 and 2; close z 1.5, 2 and 2.5; target 4R and 6R. All used a 3 x ATR stop, chosen from an earlier 24-cell grid in the same period, where a 1.5 x ATR stop returned less in 10 of 12 pairs. All 30 ended positive. The chosen setting is volume z 1.5, close z 2 and target 4R. It is next to the best cell rather than on it: the best cell, at +42.1%, uses the 6R target, and 4R was kept as the more conservative of the two. I then checked the trend filter on its own nine-cell grid (EMA 100, 200 and 400 × slope lookback 5, 20 and 60 bars). All nine ended positive, with profit factors from 1.79 to 2.53, and I kept EMA 200 over 20 bars.
- **The 30-bar time stop** was set before any run and not tuned. Because it is the most common exit, its sensitivity is shown below for both periods.
- **2023–2025 (out-of-sample):** I ran this only after the choice above was fixed. The same 30-cell grid is shown so the choice can be judged: all 30 ended positive here too.

| Run | Return | Max DD | Trades | PF |
| --- | ---: | ---: | ---: | ---: |
| Volume thrust, 2019–2022 (`backtest-insample.json`) | +35.01% | 4.93% | 61 | 2.30 |
| Volume thrust, 2023–2025 (`backtest.json`) | **+18.07%** | **5.64%** | 44 | 1.78 |
| Same rules, volume filter off, 2023–2025 (`backtest-volume-off.json`) | +3.07% | 10.50% | 71 | 1.07 |
| Same rules, trend filter off, 2023–2025 (`backtest-trend-off.json`) | +7.84% | 10.15% | 67 | 1.20 |
| Buy and hold BTC, 2023–2025 (close to close, no fees) | +430.1% | 34.4% | 1 | |

What this shows:

- **Volume is what makes it work.** The same price thrusts without the volume filter made 3.07% in 2023–2025, with almost twice the drawdown. Across the grids, at the same close z and target, every cell with volume z of 1 or more has a smaller drawdown than every cell with the volume filter off or at 0, in both periods. In 2023–2025 it also has a higher return and profit factor in every case. In 2019–2022 the return gain is not uniform: at volume z 2, the return is lower than with the filter off.
- **The trend filter matters too.** Without it, the strategy also buys thrusts in falling markets, and the drawdown nearly doubles.
- **It does not compete with holding BTC on return.** It risks 1% per trade and is in the market about a sixth of the time. Over a period when BTC rose more than fivefold, holding it did far better. What this strategy offers is a small, controlled drawdown, not a high return.

<details><summary>Time-stop sensitivity (other settings as chosen)</summary>

| Time stop | 2019–2022 return | Max DD | PF | 2023–2025 return | Max DD | PF |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 10 bars | +5.4% | 5.5% | 1.24 | +11.9% | 4.0% | 1.71 |
| 20 bars | +10.3% | 5.9% | 1.38 | +15.3% | 4.9% | 1.73 |
| **30 bars** | **+35.0%** | 4.9% | 2.30 | **+18.1%** | 5.6% | 1.78 |
| 45 bars | +34.3% | 6.0% | 2.28 | +11.9% | 6.3% | 1.45 |
| 60 bars | +29.8% | 5.1% | 2.03 | +8.7% | 6.3% | 1.29 |

Every value is profitable in both periods. The in-sample jump from 20 to 30 bars is large, which means a few long-running trades carry much of the 2019–2022 result. Keep that in mind when reading the in-sample figure.

</details>

<details><summary>In-sample sweep, 2019–2022 (chosen setting in bold; stop 3 x ATR, time stop 30 bars)</summary>

| Volume z > | Close z > | Target | Return | Max DD | Trades | PF |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| off | 1.5 | 4R | +22.2% | 9.7% | 117 | 1.34 |
| off | 1.5 | 6R | +19.9% | 9.7% | 116 | 1.30 |
| off | 2 | 4R | +25.5% | 6.6% | 93 | 1.52 |
| off | 2 | 6R | +31.2% | 6.6% | 91 | 1.64 |
| off | 2.5 | 4R | +24.9% | 6.7% | 63 | 1.76 |
| off | 2.5 | 6R | +25.9% | 7.7% | 63 | 1.78 |
| 0 | 1.5 | 4R | +20.9% | 8.8% | 104 | 1.35 |
| 0 | 1.5 | 6R | +24.5% | 8.8% | 102 | 1.40 |
| 0 | 2 | 4R | +23.5% | 6.6% | 88 | 1.48 |
| 0 | 2 | 6R | +29.1% | 6.6% | 86 | 1.59 |
| 0 | 2.5 | 4R | +26.4% | 7.1% | 58 | 1.84 |
| 0 | 2.5 | 6R | +27.4% | 7.1% | 58 | 1.86 |
| 1 | 1.5 | 4R | +22.8% | 7.0% | 75 | 1.58 |
| 1 | 1.5 | 6R | +24.3% | 7.0% | 73 | 1.63 |
| 1 | 2 | 4R | +34.1% | 4.8% | 64 | 2.16 |
| 1 | 2 | 6R | +37.3% | 5.0% | 61 | 2.36 |
| 1 | 2.5 | 4R | +23.0% | 5.7% | 47 | 1.96 |
| 1 | 2.5 | 6R | +18.0% | 6.0% | 47 | 1.77 |
| 1.5 | 1.5 | 4R | +24.5% | 7.1% | 70 | 1.67 |
| 1.5 | 1.5 | 6R | +31.1% | 7.1% | 68 | 1.84 |
| 1.5 | 2 | 4R | **+35.0%** | 4.9% | 61 | 2.30 |
| 1.5 | 2 | 6R | +42.1% | 4.9% | 59 | 2.57 |
| 1.5 | 2.5 | 4R | +20.7% | 5.8% | 42 | 2.06 |
| 1.5 | 2.5 | 6R | +18.3% | 5.8% | 42 | 1.95 |
| 2 | 1.5 | 4R | +17.4% | 5.4% | 50 | 1.77 |
| 2 | 1.5 | 6R | +17.8% | 5.5% | 49 | 1.78 |
| 2 | 2 | 4R | +22.5% | 4.3% | 44 | 2.31 |
| 2 | 2 | 6R | +22.9% | 4.4% | 44 | 2.32 |
| 2 | 2.5 | 4R | +14.9% | 5.0% | 36 | 1.85 |
| 2 | 2.5 | 6R | +12.9% | 5.5% | 36 | 1.74 |

</details>

<details><summary>Out-of-sample sweep, 2023–2025 (same grid, for judging the choice; not used to make it)</summary>

| Volume z > | Close z > | Target | Return | Max DD | Trades | PF |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| off | 1.5 | 4R | +2.6% | 8.8% | 91 | 1.05 |
| off | 1.5 | 6R | +4.3% | 8.8% | 91 | 1.08 |
| off | 2 | 4R | +3.1% | 10.5% | 71 | 1.07 |
| off | 2 | 6R | +4.0% | 11.9% | 70 | 1.09 |
| off | 2.5 | 4R | +5.0% | 9.0% | 49 | 1.17 |
| off | 2.5 | 6R | +7.3% | 9.0% | 49 | 1.25 |
| 0 | 1.5 | 4R | +8.4% | 8.7% | 78 | 1.19 |
| 0 | 1.5 | 6R | +10.1% | 8.7% | 78 | 1.22 |
| 0 | 2 | 4R | +7.3% | 7.8% | 65 | 1.18 |
| 0 | 2 | 6R | +8.1% | 8.9% | 64 | 1.20 |
| 0 | 2.5 | 4R | +4.8% | 7.6% | 48 | 1.17 |
| 0 | 2.5 | 6R | +7.1% | 7.6% | 48 | 1.24 |
| 1 | 1.5 | 4R | +18.5% | 6.9% | 55 | 1.64 |
| 1 | 1.5 | 6R | +20.4% | 6.9% | 55 | 1.70 |
| 1 | 2 | 4R | +17.0% | 6.9% | 50 | 1.63 |
| 1 | 2 | 6R | +17.5% | 6.9% | 49 | 1.65 |
| 1 | 2.5 | 4R | +10.5% | 5.0% | 38 | 1.49 |
| 1 | 2.5 | 6R | +12.9% | 5.0% | 38 | 1.60 |
| 1.5 | 1.5 | 4R | +16.9% | 5.9% | 49 | 1.65 |
| 1.5 | 1.5 | 6R | +17.4% | 5.9% | 48 | 1.66 |
| 1.5 | 2 | 4R | **+18.1%** | 5.6% | 44 | 1.78 |
| 1.5 | 2 | 6R | +18.6% | 5.6% | 43 | 1.81 |
| 1.5 | 2.5 | 4R | +11.5% | 4.7% | 34 | 1.62 |
| 1.5 | 2.5 | 6R | +13.9% | 4.7% | 34 | 1.74 |
| 2 | 1.5 | 4R | +12.9% | 5.2% | 42 | 1.58 |
| 2 | 1.5 | 6R | +13.4% | 5.2% | 41 | 1.60 |
| 2 | 2 | 4R | +12.3% | 5.2% | 40 | 1.54 |
| 2 | 2 | 6R | +12.8% | 5.2% | 39 | 1.57 |
| 2 | 2.5 | 4R | +12.1% | 4.4% | 30 | 1.69 |
| 2 | 2.5 | 6R | +14.5% | 4.4% | 30 | 1.82 |

</details>

Each sweep cell is `backtest-insample.json` or `backtest.json` with `parameterOverrides` set to `volZ`, `priceZ` and `targetR`.

## Limits

- This is a backtest on one market over seven years, with fills modelled by the engine. It says nothing about live profitability.
- Spot, long only: in a falling market the strategy stays flat instead of making money.
- The sample is small, with 44 trades in the reported period and 61 in-sample. A handful of trades decides the result.
- The results depend on the 0.1% fee and on the bar fill model. A thrust bar's high is often far above its close, so the modelled entry is worse than the close.
- Two sweeps of 30 cells each, plus the stop and trend checks, are still a search. The 2023–2025 period is the only part not used to choose the setting.

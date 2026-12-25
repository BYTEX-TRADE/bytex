# KAMA volatility regime (C# strategy)

A long-only BTCUSDT spot strategy built on **Kaufman's adaptive moving average (KAMA)**.
KAMA speeds up when price moves efficiently and slows down when price chops, so the same
line is both the entry reference and the exit. A second, slow KAMA decides whether the
market is in a regime worth trading at all, and every position is sized from its distance
to an ATR stop, so the volatility of the moment sets the position size.

The KAMA calculation lives inside this directory (`KaufmanAverage.cs`), so the entry is
standalone on `main` and does not depend on any indicator pull request.

## Market, data and timeframe

- **Instrument:** `bx-market:v2/BINANCE/BTCUSDT`, spot, cash account, no leverage. Tick 0.01 USDT, step 0.00001 BTC, 0.1% maker and taker fee.
- **Candles:** 4-hour, `bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`.
- **Period:** 2021-01-01 04:00 to 2026-12-01 00:00 UTC (bar close times), 12,960 bars, no gaps. It covers the 2021 bull market, the 2022 bear market, the 2023–24 recovery and 2025–26.
- **Source:** Binance's public monthly kline archive (`data.binance.vision`). Every zip is checked against the `.CHECKSUM` file Binance publishes beside it. The merged CSV has SHA-256 `18e0506218836e69a7929e4b08b97126ebd35f2a67ba157c0711b34d7f0410b3`.
- **Timestamps:** Binance stamps a kline with its open time; the engine stamps a bar with its close, so each row is imported as open time + 4 h. Archives before 2025 use milliseconds and from 2025 microseconds; the script handles both.
- **Split:** tuning = 2021-01 to 2023-12 (`backtest-tuning.json`), holdout = 2024-01 to 2026-11 (`backtest-holdout.json`). Each period starts flat with 100,000 USDT. The holdout was run after the parameters were fixed and nothing was re-tuned afterwards.

## Rules

| | |
| --- | --- |
| Signal average | KAMA(10, 2, 30) of the close |
| Regime average | KAMA(200, 2, 30) of the close |
| Regime | the regime KAMA is higher than it was 12 bars (2 days) ago |
| Entry | flat, cooldown over, close > signal KAMA, signal KAMA higher than it was 6 bars ago, and the regime holds |
| Entry order | limit buy at the signal close, resting for 2 bars; if it has not filled, it is cancelled (no chase) |
| Stop | resting reduce-only stop-market at the entry fill − 2 × ATR(14), where ATR is Wilder's |
| Size | quantity such that a stop-out loses 1% of the free USDT balance, capped at 95% of that balance in notional |
| Signal exit | close < signal KAMA: cancel the stop and rest a reduce-only limit sell at that close for 2 bars; if it has not filled, cancel it and exit with a market order |
| Cooldown | after a losing position closes, no new entry for 3 bars |

**Why limit orders.** With candle data the engine fills a market order halfway from the
close toward the high for a buy, or toward the low for a sell (see `docs/concepts/backtesting.md`).
On 4-hour BTC candles that is a large cost per round trip. Resting a limit at the signal
close avoids it when the next bars trade back to that price, and the 2-bar deadline keeps
an exit from waiting forever. The control `backtest-control.json` runs the identical rules
with market orders and shows how much of the result depends on this execution choice.

## Reproduce

From the repository root (.NET 10 SDK):

```sh
# 1. data: downloads the monthly archives, verifies checksums, builds ./kama-regime-catalog
bash examples/community/piolpro-kama-volatility-regime/prepare-data.sh

# 2. build the plugin
dotnet build examples/community/piolpro-kama-volatility-regime/Bytex.Community.KamaVolatilityRegime.csproj -c Release -o ./plugins-kama

# 3. full period, tuning, holdout, and the two controls
for c in backtest backtest-tuning backtest-holdout backtest-control backtest-control-no-regime; do
  dotnet run --project src/Bytex.Cli -c Release -- --plugins ./plugins-kama backtest \
    --config examples/community/piolpro-kama-volatility-regime/$c.json --output ./kama-regime-reports
done

# 4. unit tests of KAMA (against an independent 50-digit reference) and Wilder ATR
dotnet test examples/community/piolpro-kama-volatility-regime/tests
```

Two runs of `backtest.json` produce identical `result.json` files apart from `runStarted`,
`runFinished` and `elapsedSeconds`, and byte-identical `fills.csv`.

## Results (USDT, starting balance 100,000.00, all positions closed at the end)

| Run | Orders | Positions | Win rate | Ending USDT | Return | Fees | Max drawdown | Sharpe | Profit factor |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Full, 2021-01 to 2026-11 (`result.json`) | 948 | 327 | 30.9% | **178,017.16** | **+78.02%** | 35,421.18 | 13,895.60 (8.45%) | 0.80 | 1.49 |
| Tuning, 2021-01 to 2023-12 (`result-tuning.json`) | 445 | 154 | 32.5% | 137,579.00 | +37.58% | 11,996.80 | 10,374.08 (8.08%) | 0.85 | 1.59 |
| Holdout, 2024-01 to 2026-11 (`result-holdout.json`) | 475 | 163 | 30.7% | 132,436.96 | **+32.44%** | 16,740.36 | 10,337.65 (8.45%) | 0.81 | 1.50 |
| Control: same rules, market orders (`result-control.json`) | 942 | 329 | 26.1% | 95,743.97 | −4.26% | 25,951.09 | 20,005.79 (17.28%) | −0.01 | 0.97 |
| Control: limit orders, no regime filter (`result-control-no-regime.json`) | 1,647 | 566 | 26.1% | 132,532.50 | +32.53% | 49,432.64 | 24,015.32 (19.70%) | 0.37 | 1.14 |

Buy and hold over the same candles: +47% in the tuning period, +40% in the holdout, +106% over the full period. The strategy earns less than buy and hold in strong bull years, and loses far less in falling years.

Realized PnL by close year, full run, from `positions.csv`:

| Year | Positions | Realized PnL (USDT) | Buy and hold |
| --- | ---: | ---: | ---: |
| 2021 | 47 | +9,024.93 | +58.1% |
| 2022 | 38 | −4,829.03 | −63.8% |
| 2023 | 69 | +33,383.10 | +157.2% |
| 2024 | 74 | +22,230.94 | +121.0% |
| 2025 | 51 | +6,221.97 | −7.0% |
| 2026 (to Nov 30) | 48 | +11,985.25 | −31.9% |

Of the 327 exits, 294 were the limit exit and 33 were the protective stop. Every entry limit filled.

## What the evidence says

- **Execution decides whether this strategy makes money.** The same signals with market orders lose 4.26% over the full period. With limit orders at the signal close they make 78.02%. Anyone running it live should expect results between those two, depending on how often a resting order at the last close fills.
- **The regime filter is what keeps the drawdown small.** Without it the strategy still makes 32.53%, but takes 566 trades instead of 327 and its maximum drawdown rises from 8.45% to 19.70%.
- **The holdout held up.** +32.44% with an 8.45% drawdown, close to the tuning period's +37.58% and 8.08%. Only 2022 lost money, and it lost 4.8% while BTC fell 64%.
- **Limits.** Fills are simulated from candles, all recorded as taker, and queue position is not modelled. A live limit at the previous close may fill less often than the backtest shows.

## How the parameters were chosen

A Python prototype of the rules, using next-open fills, was run on the tuning period only
(2021–2023) over a grid of KAMA periods, slope lookbacks, stop distances and efficiency
thresholds. An efficiency-ratio gate did not help out of sample, so `minEfficiency` is 0 and
the gate is off. The chosen values (KAMA 10, regime KAMA 200, slopes 6 and 12, stop 2 ATR,
1% risk) sit in a neighbourhood where nearby values stay profitable in both periods in the
prototype. The engine's adverse market-fill rule was only noticed afterwards, which is why
the limit-order execution was added; the signal parameters were not changed after that.

Written with AI assistance and run locally.

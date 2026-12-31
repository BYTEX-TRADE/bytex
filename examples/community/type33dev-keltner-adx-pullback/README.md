# Keltner Trend-Regime Pullback

## Idea

Buying a dip only makes sense while the market is still trending up. This strategy waits for price to drop through the lower Keltner band and then close back above it, and it only takes that reclaim when two regime checks agree: the Keltner midline (EMA 20) is above a slower EMA (50), and ADX(14) is above 18. A reclaim in a flat or falling market is skipped.

It is long only and holds one position at a time.

## Market and timeframe

- Market: Binance spot `bx-market:v2/BINANCE/BTCUSDT`, cash account
- Input: 1-hour OHLCV bars, `bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider`
- Period: 2024-01-01 01:00 UTC to 2026-12-29 00:00 UTC, 26,232 bars

The first version of this entry ran on the 5,000 synthetic 1-minute bars from `write-sample-catalog`. On that data the strategy made 4 trades and fees were most of the loss, which says little about the rules. This version uses real hourly Binance candles over three years.

## Entry and exit rules

Entry, checked on bar close while flat. All of these must hold:

1. The close crosses back above the lower Keltner band (EMA 20, 1.5 x ATR 14).
2. The Keltner midline is above EMA 50.
3. ADX(14) is above 18.
4. The risk gates are open: no entry for 12 bars after a losing exit (`risk.cooldown`), and no entry once realized losses for the UTC day reach 3% of the balance (`risk.dailyLoss`).

Sizing and exits:

- Size: `riskPercent` of 1%, meaning the quantity is chosen so that a stop-out loses about 1% of the balance. The stop used for sizing is the lower band at the signal bar, which sits close to the entry, so without a ceiling the order grows toward the whole balance. `maxPercentOfBalance: 25` caps each position at a quarter of the free balance. In this run the cap binds on most entries.
- Stop: lower Keltner band minus 1.5 x ATR(14), placed as a stop-market order.
- Target: 2.5R, placed as a limit order.
- Trail: the stop moves to breakeven once the trade is 1.2R in profit.
- Time stop: close at market after 60 bars (60 hours) if neither stop nor target was hit.

## Data

The candles come from Binance's public klines API, no key needed. `prepare_data.py` downloads them and moves each timestamp from the kline open time to the bar close time, which is how Bytex stamps bars.

```bash
python3 examples/community/type33dev-keltner-adx-pullback/prepare_data.py btcusdt-1h.csv
sha256sum btcusdt-1h.csv
```

Expected: `wrote 26232 bars to btcusdt-1h.csv, gaps: 0` and

```
1e8c2685202ea5b91bdc796ea8d42badf0c55398223d3cf377f910ae6845af2f  btcusdt-1h.csv
```

Build the catalog from the repository root:

```bash
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
```

`fetch-instruments` stores the instrument definition Binance returns on the day it runs. Tick size, lot size and fees for BTCUSDT have been stable, but if Binance changes them the fills can differ slightly.

## Run the backtest

Engine 1.0.1, commit `0cc833d`, .NET SDK 10.0.405, Debian 13.

```bash
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/type33dev-keltner-adx-pullback/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/type33dev-keltner-adx-pullback/backtest.json \
  --output ./reports
```

Validation prints `Keltner Trend-Regime Pullback: valid (0 warnings)`. The result is written to `reports/type33dev-keltner-adx-pullback/result.json`, and a copy is committed here as `result.json`. Running it twice gave the same file apart from the run timestamps and elapsed time.

## Results (USDT)

From `backtest.json`: Binance cash account, starting balance 100,000 USDT, default fee and fill model of the simulated venue (BTCUSDT taker and maker fee 0.1%).

| Figure | Value |
| --- | ---: |
| Start balance | 100,000.00 |
| End balance | 97,845.57 |
| Net PnL | -2,154.43 (-2.15%) |
| Fees | 5,083.90 |
| Max drawdown | 4,992.90 (4.86%) |
| Orders | 315 |
| Closed positions | 101 (31 winners, 70 losers, 30.7%) |
| Profit factor | 0.91 |
| Sharpe | -0.17 |

Net PnL is after fees, so before fees the trades made about 2,929 USDT. Exits: 64 stops, 25 targets, 12 market exits from the time stop. The position was open about 8.5% of the time. The worst trade lost 1,019.71 USDT, about 1% of the balance.

By calendar year of the exit:

| Year | Trades | Net PnL |
| --- | ---: | ---: |
| 2024 | 29 | +1,198.18 |
| 2025 | 33 | -46.29 |
| 2026 | 39 | -3,306.32 |

Buying at the first open (42,283.58) and holding to the last close (49,024.35) would have returned about +15.9% over the same period.

The honest reading: the regime filter keeps the strategy out of the market most of the time and the drawdown small, but on hourly BTCUSDT the edge before costs is thin and fees take it away. 2024 was positive, 2026 was not. I did not tune the parameters on this data; they are the same values as in the first version, apart from the position cap and the switch to hourly bars.

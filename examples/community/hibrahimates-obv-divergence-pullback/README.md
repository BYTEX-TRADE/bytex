# OBV divergence pullback (`BTCUSDT`, 1h)

A JSON v2 strategy document (`strategy.json`, no C#) submitted by `hibrahimates` for the BYTEX community strategy track.

## Idea in plain words

On-balance volume (OBV) adds a bar's volume on up closes and subtracts it on down closes, so it tracks whether volume is flowing in or out. A **bullish OBV divergence** is when price prints a lower low while OBV prints a higher low: sellers pushed price down, but less volume went with the move than before.

The strategy only looks for that in an **uptrend**. When the divergence appears, the setup is **armed**. It buys only when price then **closes back above its EMA 20**, which is the pullback ending. The arm is dropped if price closes below the EMA 200 (the uptrend is gone) or when a position closes.

Long only, one position at a time, spot cash account. No martingale, no averaging down.

## Market and timeframe

- **Instrument:** `bx-market:v2/SIM/BTCUSDT` (spot, BTC / USDT)
- **Candle series:** `bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider` (1h last-traded bars)
- **Dataset:** public Binance spot klines from Binance's official market-data mirror `https://data-api.binance.vision/api/v3/klines`
  - **Primary period:** `2025-01-01T00:00:00Z` to `2026-12-31T23:00:00Z` (17,520 closed 1h bars)
  - **Committed checksum:** `data/btcusdt-1h.csv.sha256` = `6a4ad384a15dcc1e19b8815313d973fc8c9889839329ea1358110f314fb9f4cb`
- **Starting balance:** `100,000 USDT` (cash account)
- **Fees:** 0.10% maker / 0.10% taker, as defined on the instrument. No extra slippage model.
- **Engine:** commit `3019939dab7045b6fc9102ba1a93f1e6407f760e` (Engine 1.0.3), .NET SDK 10.0.405
- The CSV files are not committed. `fetch_data.py` downloads them and refuses to keep a file whose SHA-256 differs from the committed checksum.

## Entry, exit and risk rules

All nodes are built-in `Bytex.Documents` v2.0 nodes.

- **Uptrend filter:** `close > EMA(200)` (`aboveTrend`) and `EMA(50) > EMA(200)` (`midAboveTrend`).
- **Arm:** `cond.pattern.divergence` bullish, lookback 24 bars, price = close, oscillator = OBV. Its pulse sets `flow.latch` (`armed`). The latch resets when `close < EMA(200)` and when the entry phase is entered again after a position closes.
- **Trigger:** `close` crosses above `EMA(20)` on the bar close (`reclaim`).
- **Risk gates:** at most 1 open position (`risk.maxPositions`), and no entry for 6 bars after a losing close (`risk.cooldown`).
- **Entry order:** market buy, sized so that 0.5% of the balance is at risk to the stop, capped at 20% of free balance, only when flat.
- **Stop:** `close - 2 x ATR(14)` of the signal bar, wired into both `act.order:stop` (for sizing) and `risk.exit:stopLevel`.
- **Target:** 2R (twice the entry-to-stop distance).
- **Time stop:** close after 48 bars if neither stop nor target is hit. No trailing stop.

Parameters were fixed before the runs and were not swept.

## Results

Produced by `bytex backtest`. All figures are in USDT.

| Run | Market / period | Bars | Orders | Closed trades (W/L) | Win rate | End balance | Net PnL | Fees | Max drawdown | Sharpe / Sortino | Profit factor | Expectancy |
| --- | --- | ---: | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **Primary** (`result.json`) | BTCUSDT 1h, 2025-01-01 .. 2026-12-31 | 17,520 | 134 | 42 (14 / 28) | 33.3% | 97,814.38 | **-2,185.62 (-2.19%)** | 1,659.77 | 2,283.88 (2.28%) | -0.69 / -0.93 | 0.67 | -52.04 |
| Out-of-sample pair (`oos-ethusdt-1h/result.json`) | ETHUSDT 1h, 2025-01-01 .. 2026-12-31 | 17,520 | 119 | 39 (14 / 25) | 35.9% | 97,057.10 | -2,942.90 (-2.94%) | 1,527.03 | 4,118.03 (4.07%) | -0.60 / -0.80 | 0.70 | -75.46 |
| Out-of-sample period (`oos-btc-4h-2023-2024/result.json`) | BTCUSDT 4h, 2023-01-01 .. 2024-12-31 | 4,386 | 55 | 17 (8 / 9) | 47.1% | 101,810.63 | +1,810.63 (+1.81%) | 576.31 | 4,038.62 (4.04%) | 0.34 / 0.52 | 1.43 | +106.51 |

Figures a reviewer can check in the primary `result.json`: `totalOrders` = 134, `trades.closedPositions` = 42, `currencies[USDT].endingBalance` = 97814.37625778, `currencies[USDT].maxDrawdown` = 2283.87817388.

**Honest takeaway:** the idea lost money after fees on both 1h markets in 2025-2026 (BTC -2.19%, ETH -2.94%). It made +1.81% on BTCUSDT 4h in 2023-2024, but that is only 17 trades. On the primary run the average winner (+319.18) was larger than the average loser (-237.65), but the 33% win rate and 1,659.77 USDT of fees left the result negative. Drawdowns stayed small (under 4.1%) because each trade risks 0.5%.

## Limitations

- Small samples: 42, 39 and 17 closed trades.
- Negative expectancy on both 2025-2026 runs.
- Fees of 0.10% per side weigh heavily on 1h trades; no slippage is modelled.
- The out-of-sample documents differ from `strategy.json` only in the instrument (and, for the 4h run, the candle step).

## How to reproduce

From this directory (`examples/community/hibrahimates-obv-divergence-pullback/`), with `CLI` pointing at the repository's `src/Bytex.Cli`:

```bash
CLI=../../../src/Bytex.Cli

# 1. Download the datasets and verify them against the committed checksums
python3 fetch_data.py btcusdt-1h ./data
python3 fetch_data.py ethusdt-1h ./data
python3 fetch_data.py btcusdt-4h-2023-2024 ./data

# 2. Primary run: BTCUSDT 1h
dotnet run --project "$CLI" -c Release -- catalog add-instrument --path ./data/catalog --file ./instrument-btcusdt.instrument.json.txt
dotnet run --project "$CLI" -c Release -- catalog import-csv --path ./data/catalog --file ./data/btcusdt-1h.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project "$CLI" -c Release -- documents validate --document ./strategy.json --catalog ./data/catalog
dotnet run --project "$CLI" -c Release -- backtest --config ./backtest.json --output ./reports
cp ./reports/hibrahimates-obv-div-btc-1h/result.json ./result.json

# 3. Out-of-sample pair: ETHUSDT 1h (fresh catalog)
rm -rf ./data/catalog
dotnet run --project "$CLI" -c Release -- catalog add-instrument --path ./data/catalog --file ./instrument-ethusdt.instrument.json.txt
dotnet run --project "$CLI" -c Release -- catalog import-csv --path ./data/catalog --file ./data/ethusdt-1h.csv \
  --kind bars --instrument bx-market:v2/SIM/ETHUSDT \
  --candle-series bx-candle:v2/SIM/ETHUSDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project "$CLI" -c Release -- backtest --config ./backtest-ethusdt.json --output ./reports
cp ./reports/hibrahimates-obv-div-eth-1h/result.json ./oos-ethusdt-1h/result.json

# 4. Out-of-sample period: BTCUSDT 4h, 2023-2024 (fresh catalog)
rm -rf ./data/catalog
dotnet run --project "$CLI" -c Release -- catalog add-instrument --path ./data/catalog --file ./instrument-btcusdt.instrument.json.txt
dotnet run --project "$CLI" -c Release -- catalog import-csv --path ./data/catalog --file ./data/btcusdt-4h-2023-2024.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project "$CLI" -c Release -- backtest --config ./backtest-btc-4h-2023-2024.json --output ./reports
cp ./reports/hibrahimates-obv-div-btc-4h-2023-2024/result.json ./oos-btc-4h-2023-2024/result.json
```

Each document validates with 0 warnings. Rerunning a configuration reproduces the same figures.

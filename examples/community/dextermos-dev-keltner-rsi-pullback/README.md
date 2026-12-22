# Keltner RSI Trend Pullback (`dextermos-dev`)

A trend-pullback strategy for Bytex built as a declarative `schemaVersion 2.0` document.

## Logic
- **Trend Filter:** `close > EMA(50)` (`ind.ema`).
- **Pullback Trigger:** `close < Keltner(20, 0.8, 10).Lower` (`ind.keltner`) with `RSI(14) < 50` (`ind.rsi`).
- **Risk Management (`risk.exit`):** `1.5x ATR(14)` stop-loss from entry, `2.0R` profit target (`unit: "r"`), and automatic breakeven trail after `+1R`.

## Validation & Backtest (`.NET 10.0.405`)
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-keltner-rsi-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-keltner-rsi-pullback/backtest.json --output ./reports
```

- **Document Validation:** `Keltner RSI Trend Pullback: valid (0 warnings)`
- **Backtest (`5,000` 1m bars in `0.153s`):** `51` orders, `17` positions (`16` closed, `1` open), `25.0%` win rate (`4` winners, `12` losers), `0.06%` max drawdown.

## Reproduce the Run
1. Validate the strategy document:
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-keltner-rsi-pullback/strategy.json
```
2. Generate the deterministic synthetic dataset (`market=SIM`, `instrument=bx-market:v2/SIM/BTCUSDT`, `bars=5000` 1m bars, `start=2025-01-01T00:01:00Z`, `seed=42`) and import it into `./catalog`:
```sh
python3 examples/community/dextermos-dev-keltner-rsi-pullback/generate_bars.py --seed 42 --bars 5000 --start 2025-01-01T00:01:00Z --out btc_1m.csv
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/dextermos-dev-keltner-rsi-pullback/sim-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btc_1m.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider \
  --columns timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume
```
3. Run the backtest:
```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-keltner-rsi-pullback/backtest.json --output ./reports
```

## Reported Figures (`result.json`)
- **Market / Instrument:** `SIM` / `bx-market:v2/SIM/BTCUSDT` (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Dataset:** `5,000` 1m bars (`2025-01-01T00:01:00Z` -> `2025-01-04T11:20:00Z`, `seed=42` via `generate_bars.py`) in `0.149s`
- **Orders / Positions:** `171` orders, `57` closed positions (`0` open)
- **Starting Balance:** `1,000,000.00 USDT` + `10.00 BTC`
- **Ending USDT Balance:** `995,967.24 USDT` (`-4,032.76 USDT` / `-0.40%`, fees `1,454.06 USDT`)
- **Max Drawdown:** `4,032.76 USDT` (`0.40%`)

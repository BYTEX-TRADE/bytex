# ADX EMA Trend Following (`dextermos-dev`)

A trend-following strategy for Bytex built as a declarative `schemaVersion 2.0` document.

## Logic
- **Trend Direction:** `EMA(9)` above `EMA(21)` (`ind.ema`).
- **Trend Strength & Directional Bias:** `ADX(14) > 20` and `+DI > -DI` (`ind.adx`).
- **Risk Management (`risk.exit`):** `1.5x ATR(14)` stop-loss from entry, `2.0R` profit target (`unit: "r"`), and automatic breakeven trail after `+1R`.

## Validation & Backtest (`.NET 10.0.405`)
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-adx-ema-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-adx-ema-trend/backtest.json --output ./reports
```

- **Document Validation:** `ADX EMA Trend Following: valid (0 warnings)`
- **Backtest (`5,000` 1m bars in `0.165s`):** `432` orders, `144` positions (`143` closed, `1` open), `30.8%` win rate (`44` winners, `99` losers).

## Reproduce the Run
1. Validate the strategy document:
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-adx-ema-trend/strategy.json
```
2. Generate the deterministic synthetic dataset (`market=SIM`, `instrument=bx-market:v2/SIM/BTCUSDT`, `bars=5000` 1m bars, `start=2025-01-01T00:01:00Z`, `seed=42`) and import it into `./catalog`:
```sh
python3 examples/community/dextermos-dev-adx-ema-trend/generate_bars.py --seed 42 --bars 5000 --start 2025-01-01T00:01:00Z --out btc_1m.csv
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/dextermos-dev-adx-ema-trend/sim-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btc_1m.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider \
  --columns timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume
```
3. Run the backtest:
```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-adx-ema-trend/backtest.json --output ./reports
```

## Reported Figures (`result.json`)
- **Market / Instrument:** `SIM` / `bx-market:v2/SIM/BTCUSDT` (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Dataset:** `5,000` 1m bars (`2025-01-01T00:01:00Z` -> `2025-01-04T11:20:00Z`, `seed=42` via `generate_bars.py`) in `0.188s`
- **Orders / Positions:** `744` orders, `248` closed positions (`0` open)
- **Starting Balance:** `1,000,000.00 USDT` + `10.00 BTC`
- **Ending USDT Balance:** `1,007,267.25 USDT` (`+7,267.25 USDT` / `+0.73%`, fees `6,265.26 USDT`)
- **Max Drawdown:** `508.08 USDT` (`0.05%`)

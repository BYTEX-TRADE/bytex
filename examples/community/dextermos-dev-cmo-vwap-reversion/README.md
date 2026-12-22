# CMO VWAP Mean Reversion

Enters long on 1m bars when Chande Momentum Oscillator(14) drops below -35 while price is discounted below daily VWAP, targeting a 2.0R snapback with a 1.5x ATR stop and +1R breakeven trail.

## Reproducible Backtest
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-cmo-vwap-reversion/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-cmo-vwap-reversion/backtest.json
```

## Reproduce the Run
1. Validate the strategy document:
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-cmo-vwap-reversion/strategy.json
```
2. Generate the deterministic synthetic dataset (`market=SIM`, `instrument=bx-market:v2/SIM/BTCUSDT`, `bars=5000` 1m bars, `start=2025-01-01T00:01:00Z`, `seed=42`) and import it into `./catalog`:
```sh
python3 examples/community/dextermos-dev-cmo-vwap-reversion/generate_bars.py --seed 42 --bars 5000 --start 2025-01-01T00:01:00Z --out btc_1m.csv
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/dextermos-dev-cmo-vwap-reversion/sim-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btc_1m.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider \
  --columns timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume
```
3. Run the backtest:
```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-cmo-vwap-reversion/backtest.json --output ./reports
```

## Reported Figures (`result.json`)
- **Market / Instrument:** `SIM` / `bx-market:v2/SIM/BTCUSDT` (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Dataset:** `5,000` 1m bars (`2025-01-01T00:01:00Z` -> `2025-01-04T11:20:00Z`, `seed=42` via `generate_bars.py`) in `0.154s`
- **Orders / Positions:** `672` orders, `224` closed positions (`0` open)
- **Starting Balance:** `1,000,000.00 USDT` + `10.00 BTC`
- **Ending USDT Balance:** `988,877.55 USDT` (`-11,122.45 USDT` / `-1.11%`, fees `5,474.01 USDT`)
- **Max Drawdown:** `11,369.99 USDT` (`1.14%`)

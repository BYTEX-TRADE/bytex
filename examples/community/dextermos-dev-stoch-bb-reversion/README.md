# Stochastic Bollinger Mean Reversion

Enters long on 1m bars when close dips below Bollinger Bands(20, 2.0) lower band while Stochastic(14, 3) %K is oversold (< 25) and %K > %D turns up, protected by a 1.5x ATR stop, 2.0R target, and +1R breakeven trail.

## Reproducible Backtest
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-stoch-bb-reversion/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-stoch-bb-reversion/backtest.json
```

## Reproduce the Run
1. Validate the strategy document:
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-stoch-bb-reversion/strategy.json
```
2. Generate the deterministic synthetic dataset (`market=SIM`, `instrument=bx-market:v2/SIM/BTCUSDT`, `bars=5000` 1m bars, `start=2025-01-01T00:01:00Z`, `seed=42`) and import it into `./catalog`:
```sh
python3 examples/community/dextermos-dev-stoch-bb-reversion/generate_bars.py --seed 42 --bars 5000 --start 2025-01-01T00:01:00Z --out btc_1m.csv
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/dextermos-dev-stoch-bb-reversion/sim-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btc_1m.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider \
  --columns timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume
```
3. Run the backtest:
```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-stoch-bb-reversion/backtest.json --output ./reports
```

## Reported Figures (`result.json`)
- **Market / Instrument:** `SIM` / `bx-market:v2/SIM/BTCUSDT` (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Dataset:** `5,000` 1m bars (`2025-01-01T00:01:00Z` -> `2025-01-04T11:20:00Z`, `seed=42` via `generate_bars.py`) in `0.166s`
- **Orders / Positions:** `300` orders, `100` closed positions (`0` open)
- **Starting Balance:** `1,000,000.00 USDT` + `10.00 BTC`
- **Ending USDT Balance:** `991,032.81 USDT` (`-8,967.19 USDT` / `-0.90%`, fees `2,510.45 USDT`)
- **Max Drawdown:** `8,982.24 USDT` (`0.90%`)

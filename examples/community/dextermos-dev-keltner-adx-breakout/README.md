# Keltner ADX Trend Breakout

Enters long on 1m bars when close breaks above Keltner Channel(20, 2.0, 10) upper band while ADX(14) > 20 confirms trend strength (+DI > -DI), protected by a 1.5x ATR stop, 2.0R target, and +1R breakeven trail.

## Reproducible Backtest
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-keltner-adx-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-keltner-adx-breakout/backtest.json
```

## Reproduce the Run
1. Validate the strategy document:
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-keltner-adx-breakout/strategy.json
```
2. Generate the deterministic synthetic dataset (`market=SIM`, `instrument=bx-market:v2/SIM/BTCUSDT`, `bars=5000` 1m bars, `start=2025-01-01T00:01:00Z`, `seed=42`) and import it into `./catalog`:
```sh
python3 examples/community/dextermos-dev-keltner-adx-breakout/generate_bars.py --seed 42 --bars 5000 --start 2025-01-01T00:01:00Z --out btc_1m.csv
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/dextermos-dev-keltner-adx-breakout/sim-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btc_1m.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider \
  --columns timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume
```
3. Run the backtest:
```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-keltner-adx-breakout/backtest.json --output ./reports
```

## Reported Figures (`result.json`)
- **Market / Instrument:** `SIM` / `bx-market:v2/SIM/BTCUSDT` (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Dataset:** `5,000` 1m bars (`2025-01-01T00:01:00Z` -> `2025-01-04T11:20:00Z`, `seed=42` via `generate_bars.py`) in `0.170s`
- **Orders / Positions:** `507` orders, `169` closed positions (`0` open)
- **Starting Balance:** `1,000,000.00 USDT` + `10.00 BTC`
- **Ending USDT Balance:** `1,009,078.06 USDT` (`+9,078.06 USDT` / `+0.91%`, fees `4,280.43 USDT`)
- **Max Drawdown:** `427.71 USDT` (`0.04%`)

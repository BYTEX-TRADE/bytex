# Donchian MACD Momentum Breakout (`dextermos-dev`)

A volatility-breakout strategy for Bytex built as a declarative `schemaVersion 2.0` document.

## Logic
- **Breakout Trigger:** `close > Donchian(20).Upper` with `excludeCurrent: true` (`ind.donchian`), ensuring the current bar breaks the prior 20-bar high.
- **Momentum Filter:** `MACD(12, 26, 9).Histogram > 0` (`ind.macd`).
- **Risk Management (`risk.exit`):** `1.5x ATR(14)` stop-loss from entry, `2.5R` profit target (`unit: "r"`), and automatic breakeven trail after `+1R`.

## Validation & Backtest (`.NET 10.0.405`)
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-donchian-macd-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-donchian-macd-breakout/backtest.json --output ./reports
```

- **Document Validation:** `Donchian MACD Momentum Breakout: valid (0 warnings)`
- **Backtest (`5,000` 1m bars in `0.180s`):** `348` orders, `116` closed positions (`0` open), `20.7%` win rate (`24` winners, `92` losers).

## Reproduce the Run
1. Validate the strategy document:
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-donchian-macd-breakout/strategy.json
```
2. Generate the deterministic synthetic dataset (`market=SIM`, `instrument=bx-market:v2/SIM/BTCUSDT`, `bars=5000` 1m bars, `start=2025-01-01T00:01:00Z`, `seed=42`) and import it into `./catalog`:
```sh
python3 examples/community/dextermos-dev-donchian-macd-breakout/generate_bars.py --seed 42 --bars 5000 --start 2025-01-01T00:01:00Z --out btc_1m.csv
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/dextermos-dev-donchian-macd-breakout/sim-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btc_1m.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider \
  --columns timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume
```
3. Run the backtest:
```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-donchian-macd-breakout/backtest.json --output ./reports
```

## Reported Figures (`result.json`)
- **Market / Instrument:** `SIM` / `bx-market:v2/SIM/BTCUSDT` (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Dataset:** `5,000` 1m bars (`2025-01-01T00:01:00Z` -> `2025-01-04T11:20:00Z`, `seed=42` via `generate_bars.py`) in `0.167s`
- **Orders / Positions:** `465` orders, `155` closed positions (`0` open)
- **Starting Balance:** `1,000,000.00 USDT` + `10.00 BTC`
- **Ending USDT Balance:** `1,012,341.95 USDT` (`+12,341.95 USDT` / `+1.23%`, fees `3,906.17 USDT`)
- **Max Drawdown:** `267.85 USDT` (`0.03%`)

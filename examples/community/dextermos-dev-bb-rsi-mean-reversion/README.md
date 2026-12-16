# Bollinger RSI Mean Reversion (`dextermos-dev-bb-rsi-mean-reversion`)

An original Version 2 JSON strategy for the BYTEX Trading Engine (`examples/community/README.md`).

## Trading Idea & Rules
- **Market & Timeframe:** `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Indicators:**
  - Bollinger Bands (`ind.bbands`, `period=20`, `k=2.0`)
  - Relative Strength Index (`ind.rsi`, `period=14`)
  - Average True Range (`ind.atr`, `period=14`)
- **Entry (`entry` phase):** Opens a long market order (`0.25 BTC`, `onlyWhenFlat: true`) when the 1m bar closes below the lower Bollinger band (`bars:close < bb:lower`) **and** `RSI(14) < 32`.
- **Exit & Risk Rules (`manage` phase via `risk.exit`):**
  - **Stop Loss:** Anchored to `bb:lower` with a `1.0 × ATR(14)` buffer below the lower band.
  - **Take Profit:** Mean-reversion target at `bb:middle` (the 20-period SMA).

## Reproduce the Run
1. Validate the strategy document:
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-bb-rsi-mean-reversion/strategy.json
```
2. Generate the deterministic 5,000-bar synthetic dataset (`seed=42`, oscillating mean-reverting series around `50,000 USDT` from `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`) and import it into `./catalog`:
```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file sim-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btc_1m.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider \
  --columns timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume
```
3. Run the backtest:
```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-bb-rsi-mean-reversion/backtest.json --output ./reports
```

## Reported Figures (`result.json`)
- **Bars / Speed:** `5,000` 1m bars processed in `0.169s`
- **Orders / Positions:** `168` orders, `56` closed positions (`0` open)
- **Starting Balance:** `1,000,000.00 USDT` + `10.00 BTC`
- **Ending USDT Balance:** `998,523.25 USDT` (`-1,476.75 USDT` / `-0.15%`, fees `1,380.63 USDT`)
- **Max Drawdown:** `1,476.75 USDT` (`0.15%`)

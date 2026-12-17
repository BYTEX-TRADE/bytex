# ETH 4h Donchian Breakout + Supertrend & MFI Gate

- **Author:** `yaka612-jpg`
- **Market / Timeframe:** Binance Spot `ETHUSDT`, `4h` bars, long-only
- **Engine / SDK:** `a0e400c` · `.NET 10.0.405` (`macOS 27.2.1 arm64`)

## Rules
- **Entry (`cond.all`, flat only, `12`-bar loss cooldown):** `close > Donchian(36).upper` (`excludeCurrent: true`) + `Supertrend(14, 3.5) > 0` + `MFI(14) > 55` + `close > EMA(200)`
- **Sizing:** `40%` of free `USDT` balance (`onlyWhenFlat: true`)
- **Exit (`risk.exit` + `act.close`):** `3.0×ATR(14)` stop, `4.0R` target, `2.5×ATR` trail after `1.5R`, `120`-bar time stop, or Supertrend bearish flip (`< 0`)

## Backtest (`2023-01-01` → `2026-11-30`, `8,580` Bars)
- **Start → End:** `100,000.00 USDT` → `120,831.44 USDT` (**`+20,831.44 USDT` / `+20.83%`**)
- **Trades:** `214` orders · `67` closed positions (`40.3%` win rate · `27W / 40L`)
- **Risk:** Max Drawdown `15.00%` (`17,706.09 USDT`) · PF `1.23` · Sharpe `0.35` · Fees `5,989.29 USDT`

## Reproduce
1. Download `47` monthly `ETHUSDT-4h-YYYY-MM.zip` files (`2023-01`..`2026-11`) from `https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/4h/` and verify SHA-256 against [`data-checksums.txt`](data-checksums.txt).
2. Normalize 16-digit microsecond timestamps (`2025+`) to `unix_ms` into `ethusdt-4h.csv` (`timestamp,open,high,low,close,volume`).
3. Run:
```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./ethusdt-4h.csv --kind bars --instrument bx-market:v2/BINANCE/ETHUSDT --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/yaka612-jpg-eth-squeeze-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/yaka612-jpg-eth-squeeze-breakout/backtest.json --output ./reports
```

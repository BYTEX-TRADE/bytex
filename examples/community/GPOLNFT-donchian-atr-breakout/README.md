# Donchian ATR Breakout (C# Strategy Plugin)

A compiled C# `Strategy<DonchianAtrConfig>` implementation that trades Donchian Channel breakouts only when trend and volatility conditions agree, sizing every position from ATR risk using fixed-point `decimal` arithmetic.

## Strategy design

- **Market:** `bx-market:v2/BINANCE/BTCUSDT` (spot cash)
- **Timeframe:** 15-minute bars (`bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider`)
- **Entry conditions:**
  - `bar.Close` breaks above the prior bar's `DonchianChannel(20)` upper band
  - `bar.Close` is above `ExponentialMovingAverage(50)` (`TrendEmaPeriod`)
  - `ATR(14) / Close >= 0.0025` (`MinAtrRatio`) to filter out low-volatility chop
- **Position sizing and risk rules:**
  - Fixed-point `decimal` sizing: risks `1%` (`RiskPercent`) of free quote balance across `2.0 * ATR(14)` (`StopAtrMultiple`), capped at `25%` (`MaxBalancePercent`) of free quote balance and rounded to instrument precision via `Instrument.MakeQuantity`
  - Protective stop at `entry - 2.0 * ATR(14)`, profit target at `2.5R` (`TakeProfitR`), and trend-break exit if `bar.Close < EMA(50)`
  - Moves stop to breakeven `+0.25R` once `+1.0R` is reached
  - `4`-bar cooldown (`CooldownBars`) after any position close

## Build and reproduce

Tested on Engine commit `0cc833d` with .NET SDK `10.0.405` using 3,000 real 15-minute BTCUSDT candles from Binance public REST API (`2026-11-26T06:29:59.999Z` to `2026-12-27T12:14:59.999Z`).

1. Build the strategy plugin assembly:

```sh
dotnet build examples/community/GPOLNFT-donchian-atr-breakout/GpolnftDonchianAtr.csproj -c Release
```

2. Fetch Binance spot instrument definitions into `./catalog`:

```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments -p ./catalog --venue BINANCE --instrument-type Spot --quote USDT
```

3. Download 3,000 historical 15-minute BTCUSDT klines from Binance public `/api/v3/klines` (columns `closeTime,open,high,low,close,volume`) into `btcusdt-15m.csv` and import them:

```sh
dotnet run --project src/Bytex.Cli -- catalog import-csv -p ./catalog -f btcusdt-15m.csv -k bars -i bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider --timestamp-format unix_ms --columns "timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume"
```

4. Run the backtest with `--plugins` pointing to the built plugin directory:

```sh
dotnet run --project src/Bytex.Cli -- --plugins examples/community/GPOLNFT-donchian-atr-breakout/bin/Release/net10.0 backtest --config examples/community/GPOLNFT-donchian-atr-breakout/backtest.json --output ./reports
```

## Reported figures (`result.json`)

- **Period:** `2026-11-26T06:29:59.9990000Z` to `2026-12-27T12:14:59.9990000Z` (`3,000` 15m bars)
- **Orders:** `84`
- **Positions:** `42` (closed `42`, open `0`)
- **Win rate:** `31.0%` (`13` winners, `29` losers)
- **Starting balance:** `100,000.00 USDT`
- **Ending balance:** `96,096.66174674 USDT` (`-3,903.33825326 USDT` / `-3.90%`, fees `2,052.19303386 USDT`)
- **Max drawdown:** `3,989.48208106 USDT` (`3.99%`)

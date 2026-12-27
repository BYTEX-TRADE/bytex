# Keltner ADX Trend Pullback

A V2 JSON strategy document that buys pullbacks inside an established uptrend only when trend strength and momentum agree, protected by ATR-based stops, breakeven trailing, cooldowns, and a daily loss cap.

## Strategy design

- **Market:** `bx-market:v2/BINANCE/BTCUSDT` (spot cash)
- **Timeframe:** 15-minute bars (`bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider`)
- **Trend and regime gate:**
  - `ind.ema(13)` must be above `ind.ema(34)` (`trendUp`)
  - `ind.adx(14)` must be above `15` (`adxStrong`) to avoid range-bound chop
- **Pullback entry:**
  - `ind.rsi(14)` must be below `60` (`rsiPullback`) so entries do not chase overbought spikes
  - `bars:close` crosses above `ind.keltner(20, k=1.0, atr=14)` lower band on bar close (`reclaimLower`)
- **Position sizing and risk rules:**
  - `act.order` enters long with `10%` of free quote balance (`maxPercentOfBalance: 25%`), `onlyWhenFlat: true`
  - `risk.maxPositions`: max `1` open position on the instrument
  - `risk.cooldown`: `5` bars after any position close
  - `risk.dailyLoss`: halts new entries if daily loss reaches `2%` of balance
  - `risk.exit`: initial stop at `2.0 * ATR(14)` below entry, profit target at `2.0R`, breakeven trail (+0.2% lock-in) after `+1.0R`, and `60`-bar time stop

## Reproduce the run

Tested on Engine commit `0cc833d` with .NET SDK `10.0.405` using 3,000 real 15-minute BTCUSDT candles from Binance public REST API (`2026-11-26T06:29:59.999Z` to `2026-12-27T12:14:59.999Z`).

1. Fetch Binance spot instrument definitions into `./catalog`:

```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments -p ./catalog --venue BINANCE --instrument-type Spot --quote USDT
```

2. Download 3,000 historical 15-minute BTCUSDT klines from Binance public `/api/v3/klines` (columns `closeTime,open,high,low,close,volume`) into `btcusdt-15m.csv` and import them:

```sh
dotnet run --project src/Bytex.Cli -- catalog import-csv -p ./catalog -f btcusdt-15m.csv -k bars -i bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider --timestamp-format unix_ms --columns "timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume"
```

3. Validate the strategy document against the catalog:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/GPOLNFT-keltner-adx-pullback/strategy.json --catalog ./catalog
```

Expected output: `Keltner ADX Trend Pullback: valid (0 warnings)`.

4. Run the backtest:

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/GPOLNFT-keltner-adx-pullback/backtest.json --output ./reports
```

## Reported figures (`result.json`)

- **Period:** `2026-11-26T06:29:59.9990000Z` to `2026-12-27T12:14:59.9990000Z` (`3,000` 15m bars)
- **Orders:** `33`
- **Positions:** `11` (closed `11`, open `0`)
- **Win rate:** `18.2%` (`2` winners, `9` losers)
- **Starting balance:** `100,000.00 USDT`
- **Ending balance:** `99,245.48770408 USDT` (`-754.51229592 USDT` / `-0.75%`, fees `219.11855872 USDT`)
- **Max drawdown:** `954.54395075 USDT` (`0.95%`)

# Trend-Filtered RSI Pullback with ATR Risk (`obi1web3-rsi-ema-atr-pullback`)

A long-only trend-following pullback strategy written in BYTEX Strategy Document v2 (`schemaVersion: "2.0"`). It filters entries with a dual-EMA macro trend gate (`EMA(50) > EMA(200)`), confirms momentum recovery via `RSI(14)` holding inside a `42–62` zone for `2` consecutive 1-minute bars, sizes positions by `1%` account risk against a 20-bar swing low buffered by `1.25 * ATR(14)`, targets `2.5R`, and trails stops to breakeven at `1.2R`.

## Strategy Rules

- **Market & Timeframe:** `bx-market:v2/BINANCE/BTCUSDT` on 1-minute last-trade candles (`bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider`).
- **Trend Gate:** `EMA(50) > EMA(200)` (`cond.compare`).
- **Entry Trigger:** `RSI(14)` stays above `42` for `2` bars (`cond.holdFor`) while remaining below `62` (`cond.compare`), evaluated on bar close (`onlyWhenFlat: true`).
- **Position Sizing & Risk:** `riskPercent` (`1.0%` of free quote balance, capped at `25%` max notional share) anchored to the 20-bar swing low minus `1.25 * ATR(14)`, with a `2.5R` profit target, breakeven trail after `1.2R`, and a `180`-bar time stop.

## Reproduce the Run

Tested on **BYTEX** (`main`, `.NET 10.0.405` / Runtime `10.0.16`) using 5,000 deterministic 1-minute bars generated with the repository's `TestData.RandomWalkBars` formula (`seed = 7`, `startPrice = 50000.00`, `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`).

1. **Populate the local catalog with Binance USDT spot instruments and deterministic seed-7 bars:**
   powershell
   dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT

   $rng = [System.Random]::new(7)
   $price = 50000.0
   $ts = [DateTimeOffset]::Parse("2025-01-01T00:00:00Z")
   $lines = [System.Collections.Generic.List[string]]::new(5001)
   $lines.Add("timestamp,open,high,low,close,volume")
   for ($i = 0; $i -lt 5000; $i++) {
       $drift = ($rng.NextDouble() - 0.48) * $price * 0.002
       $open = $price
       $close = [Math]::Max(1.0, $open + $drift)
       $high = [Math]::Max($open, $close) + $rng.NextDouble() * $price * 0.001
       $low = [Math]::Min($open, $close) - $rng.NextDouble() * $price * 0.001
       $vol = 1.0 + $rng.NextDouble() * 10.0
       $ts = $ts.AddMinutes(1)
       $lines.Add(("{0},{1:F2},{2:F2},{3:F2},{4:F2},{5:F6}" -f $ts.ToString("yyyy-MM-ddTHH:mm:ssZ"), $open, $high, $low, $close, $vol))
       $price = $close
   }
   [System.IO.File]::WriteAllLines("$PWD/seed7-btcusdt-1m.csv", $lines)

   dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./seed7-btcusdt-1m.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider
   

2. **Validate the strategy document against the catalog (0 warnings):**
   powershell
   dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/obi1web3-rsi-ema-atr-pullback/strategy.json --catalog ./catalog
   

3. **Run the backtest configuration:**
   powershell
   dotnet run --project src/Bytex.Cli -- backtest --config examples/community/obi1web3-rsi-ema-atr-pullback/backtest.json --output ./reports
   

## Reported Figures (`result.json`)

- **Starting Balances:** `1,000,000.00 USDT`, `10.00 BTC`
- **Ending Balances:** `801,237.03 USDT` (`801237.02999323`), `13.68422 BTC` (with 1 open position of `3.68422 BTC` at bar 5,000)
- **Orders & Positions:** `198` orders (`367` bounded partial fills), `25` positions (`24` closed, `1` open), `66.7%` win rate (`16` winners, `8` losers)
- **Net PnL (`USDT`):** `+13,168.51 USDT` (`+1.32%` — realized `+13,730.94 USDT`, unrealized `-562.43 USDT`, fees `12,371.97 USDT`)
- **Max Drawdown (`USDT`):** `7,192.96 USDT` (`0.72%`) | **Sharpe:** `6.22` | **Sortino:** `17.59` | **Profit Factor:** `2.45`

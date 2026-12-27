# Keltner ADX Trend Pullback

A V2 JSON strategy document that buys pullbacks inside an established uptrend only when trend strength and momentum agree, protected by ATR-based stops, breakeven trailing, cooldowns, and a daily loss cap.

## Strategy design

- **Market:** `bx-market:v2/SIM/BTCUSDT` (spot cash simulation)
- **Timeframe:** 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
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

Tested on Engine commit `0cc833d` with .NET SDK `10.0.405`.

1. Generate the deterministic 20,000-bar synthetic catalog from the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

2. Validate the strategy document against the catalog:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/GPOLNFT-keltner-adx-pullback/strategy.json --catalog ./catalog
```

Expected output: `Keltner ADX Trend Pullback: valid (0 warnings)`.

3. Run the backtest:

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/GPOLNFT-keltner-adx-pullback/backtest.json --output ./reports
```

## Reported figures (`result.json`)

- **Period:** `2025-01-01T00:01:00Z` to `2025-01-14T21:20:00Z` (`20,000` bars)
- **Orders:** `141`
- **Positions:** `45` (closed `45`, open `0`)
- **Win rate:** `22.2%` (`10` winners, `35` losers)
- **Starting balance:** `100,000.00 USDT`
- **Ending balance:** `99,332.78652825 USDT` (`-667.21347175 USDT` / `-0.67%`, fees `896.50864189 USDT`)
- **Max drawdown:** `763.29575936 USDT` (`0.76%`)

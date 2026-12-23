# Asia range, London expansion

A session-timed breakout for BTC-USDT on 1-hour bars, built as a Bytex strategy document (schema 2.0). Instead of a rolling indicator signal that can fire at any hour, it only trades one specific market structure: a compressed Asia session that expands when London opens.

## Idea

- The eight completed 1h bars before 08:00 UTC form the Asia range (`level.range`, lookback 8, current bar excluded).
- Entries are only allowed in the 08:00-12:00 UTC window, Monday to Friday (`cond.time.window`).
- Buy when a bar closes above the Asia range high (`cond.cross`, bar-close confirmation), price is above the daily VWAP (`ind.vwap`), and the Asia range was compressed: range width divided by ATR(14) is below 2.5 (`ind.math` + `cond.compare`). A wide Asia range means the move already happened overnight, so those days are skipped.
- A post-loss cooldown (`risk.cooldown`, 24 bars) gates re-entry through `flow.gate`.
- Risk is 0.5% of balance per trade (`riskPercent` sizing, capped at 25% of balance notional). The stop sits 0.5 ATR below the Asia range low, the target is 2R, the stop trails to breakeven after 1R, and a 12-bar time stop closes stale trades (`risk.exit`).

## Why this is not just another EMA/RSI cross

The signal is the session structure itself (Asia compression -> London expansion), with VWAP and ATR-normalised compression as filters and a hard time window. The same breakout at 03:00 or 20:00 UTC is deliberately ignored.

## Backtest

- Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`
- Instrument: `bx-market:v2/OKX/BTC-USDT`, 1h bars (`bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider`)
- Data: OKX public history candles, BTC-USDT 1H, 2025-01-01T00:00:00Z to 2025-11-30T23:00:00Z, 8,016 bars. Acquired from `https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=1H&limit=100&after=<ms>` paging backwards from 2025-12-01, written to CSV (`timestamp,open,high,low,close,volume`), SHA-256 `10767ba5c73d70e059f8bdbac9aac7583927d3173e5f3f246baf2ad4a627c203`.
- Starting balance: 100,000 USDT, cash account, netting, OHLC-path bar execution, engine default fees/slippage.

Result (from `result.json`, produced by the run below):

| Metric | Value |
|---|---|
| Period | 2025-01-01 -> 2025-11-30 |
| Positions | 30 (19 winners, 11 losers) |
| Win rate | 63.3% |
| Net PnL | +2,245.10 USDT (+2.25%) |
| Fees paid | 1,450.07 USDT |
| Max drawdown | 1,655.87 USDT (1.64%) |
| Sharpe / Sortino | 0.97 / 1.53 |
| Profit factor | 1.66 |
| Expectancy | +74.84 USDT/trade |
| Avg duration | 10h36m |

### Sensitivity (honest note)

The compression threshold matters a lot. Sweeping `maxWidthAtr` at the same stop offset: 1.5 -> 2 trades, +0.71%; 2.0 -> 16 trades, +0.89%; 2.5 -> 30 trades, +2.25%; 3.0 -> 38 trades, -0.65%. The submitted 2.5 is the middle of the profitable band, not the sweep optimum, but the cliff at 3.0 shows this is a thin edge that fees (1,450 USDT on 30 trades) can erase. Treat it as a research starting point, not a proven live strategy.

## Reproduce

```bash
# 1. Fetch instrument definitions (public, no keys)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT

# 2. Import the archived CSV described above
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btc-usdt-okx-1h-2025.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider

# 3. Validate the document
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/daniular-asia-range-london-expansion/strategy.json --catalog ./catalog

# 4. Run the backtest (writes reports/daniular-asia-range-london-expansion/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/daniular-asia-range-london-expansion/backtest.json --output ./reports
```

Validation output: `Asia range, London expansion: valid (0 warnings)`.

AI assistance was used to build and test this entry; all numbers above come from actual local runs of the engine.

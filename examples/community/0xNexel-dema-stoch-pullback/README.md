# Dual-DEMA Stochastics Pullback (`0xNexel-dema-stoch-pullback`)

An original Schema v2.0 low-lag trend pullback strategy for Binance Spot `BTCUSDT` on 4-hour bars, verified against BYTEX Engine `1.0.1` (commit `1aa9c57`).

## Trading Idea

Standard moving-average pullbacks lag turnarounds; replacing standard EMAs with **Double Exponential Moving Averages (`ind.dema`, 21 and 55 bars)** identifies trend direction earlier, while entries wait for short-term momentum resets rather than chasing breakouts:

1. **Low-lag trend filter:** `DEMA(21) > DEMA(55)` confirms bullish structure.
2. **Pullback momentum trigger:** `Stochastics(14, 3)` `%K` crosses above `%D` (`cond.cross`, `barClose`) while `%D <= 45` (oversold/reset pullback zone).
3. **Daily circuit breaker:** `risk.dailyLoss` pauses new entries for the UTC day if realized loss reaches `3.0%` of free quote balance.

## Market & Timeframe

- **Instrument:** `bx-market:v2/BINANCE/BTCUSDT` (Spot, cash account, `10,000.00 USDT` starting balance)
- **Candle Series:** `bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`
- **Sample Window:** `2025-01-01T00:00:00Z` to `2026-01-01T04:00:00Z` (**2,192 closed 4-hour bars** stamped at close)
- **Fee & Fill Model:** Binance default maker/taker fee schedule (`10 bps` spot), `barExecution: "ohlcPath"`, `barVolumeShare: 0.10`

## Entry, Sizing & Exit Rules

- **Long Entry (`act.order`):** Market buy (`onlyWhenFlat: true`) when `DEMA(21) > DEMA(55)`, `Stoch %D <= 45`, `Stoch %K` crosses above `%D`, and `risk.dailyLoss(3%)` is `ok`.
- **Position Sizing (`riskPercent`):** Risks `1.5%` of free quote balance against the `2.0 * ATR(14)` stop (`close - 2.0 * ATR(14)` via `ind.math`), capped at `60%` (`maxPercentOfBalance: 60`) of free USDT.
- **Protective Exit, Trail & Time Stop (`risk.exit`):**
  - Initial stop-loss: `2.0 * ATR(14)` below fill price (`anchor: "entry"`).
  - Take-profit target: `2.0R` above entry.
  - Breakeven trail: moves stop to entry `+ 0.1%` once trade reaches `+1.0R`.
  - Time stop: closes position after `36` bars (`6` days on 4h bars) if neither stop nor target hits.
- **Trend-Break Exit (`act.close`):** Flattens any open long position on bar close if `DEMA(21)` crosses below `DEMA(55)`.

## How to Reproduce

All commands run from the repository root (tested on BYTEX Engine `1.0.1`, commit `1aa9c57`, with `.NET 10.0.405`).

### 1. Validate the strategy document

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/0xNexel-dema-stoch-pullback/strategy.json
```

### 2. Fetch public Binance Spot 4h data into `./catalog-btc-4h`

No exchange API key is required. Fetch the Binance `USDT` spot instrument definitions with the built-in CLI, download the 2,192 closed 4h bars (`2025-01-01T00:00:00Z` -> `2026-01-01T04:00:00Z`, stamped at bar close) to `btcusdt-4h.csv`, and import into `./catalog-btc-4h`:

```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog-btc-4h --venue BINANCE --quote USDT
python -c "import urllib.request,json,csv; cur,end,rows=1735675200000,1767225600000,[];
while cur<=end:
 b=json.loads(urllib.request.urlopen(f'https://api.binance.com/api/v3/klines?symbol=BTCUSDT&interval=4h&startTime={cur}&endTime={end}&limit=1000').read());
 rows+=[[int(k[0])+14400000,k[1],k[2],k[3],k[4],k[5]] for k in b]; cur=int(b[-1][0])+14400000 if b else end+1
w=csv.writer(open('btcusdt-4h.csv','w',newline='')); w.writerow(['timestamp','open','high','low','close','volume']); w.writerows(rows)"
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog-btc-4h --file btcusdt-4h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog-btc-4h
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/0xNexel-dema-stoch-pullback/strategy.json --catalog ./catalog-btc-4h
```

Dataset SHA-256 checksum (`btcusdt-4h.csv`, 2,192 closed 4h bars):
- `btcusdt-4h.csv`: `3940AE4E68892D574B4C509FB578CA5FA51844C890399F42A58A41C3079CDB77`

### 3. Run the backtest

```sh
dotnet run --project src/Bytex.Cli -- --log-level Warning backtest --config examples/community/0xNexel-dema-stoch-pullback/backtest.json --output ./reports
```

This writes `reports/0xNexel-dema-stoch-pullback/result.json`. Re-running produces identical results across all fills, orders, positions, equity curves, and metrics (only `runStarted`, `runFinished`, and `elapsedSeconds` differ).

## Backtest Results (`BTCUSDT` 4h Spot, `USDT`)

| Metric | Value | Notes / Units |
| --- | --- | --- |
| Iterations | `2,192` | 4-hour bars (`2025-01-01` -> `2026-01-01`) |
| Orders | `116` | Total submitted/filled orders |
| Closed / Open Positions | `31 / 1` | Sample > 30 closed trades; `0.06335 BTC` open at window end |
| Win Rate | `22.58%` | `7` winners, `24` losers |
| Starting / Ending Cash | `10,000.00 / 3,684.40 USDT` | Note: `0.06335 BTC` open spot position remains held (`totalPnl` reflects full mark-to-market) |
| Total PnL (`USDT`) | `-750.56 USDT (-7.51%)` | Realized `-778.73 USDT`, Unrealized `+28.17 USDT`, Fees `325.43 USDT` |
| Profit Factor / Expectancy | `0.55 / -24.94 USDT` | Includes `325.43 USDT` spot taker commissions (`10 bps`) |
| Max Drawdown | `956.05 USDT (9.45%)` | Marked across open equity |
| Sharpe / Sortino Ratio | `-0.81 / -1.04` | Annualized daily returns |
| Bounded Fills (`barVolumeShare`) | `0` (`0.10` cap) | Zero volume-constrained fills |

### Intra-Bar Assumption Sensitivity (`highFirst` vs `lowFirst`)

Re-running with `"barExecution": "highFirst"` and `"barExecution": "lowFirst"` yielded identical outcomes to `ohlcPath` (`31` closed / `1` open position, `-750.56 USDT (-7.51%)` total PnL, `9.45%` max drawdown), confirming zero intra-bar stop-vs-target ambiguity on these 4-hour bars.

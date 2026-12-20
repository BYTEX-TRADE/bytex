# Donchian-ADX Trend Breakout (`0xNexel-donchian-adx-breakout`)

An original Schema v2.0 non-lookahead volatility-channel breakout strategy for Binance Spot `SOLUSDT` on 4-hour bars, verified against BYTEX Engine `1.0.1` (commit `1aa9c57`).

## Trading Idea

Breakout systems frequently suffer from two structural traps: self-inclusion lookahead (comparing a bar's close against a Donchian channel that includes the current bar's own high) and sideways chop. This strategy addresses both directly in Schema v2.0:

1. **Non-lookahead breakout (`ind.donchian`, `excludeCurrent: true`, 20 bars):** Measures the upper, middle, and lower channel strictly across the 20 *prior* completed bars, so `close > donchian:upper` fires cleanly on real breakouts.
2. **Directional trend confirmation (`ind.adx`, 14 bars):** Requires trend strength `ADX >= 20` and positive directional dominance `+DI > -DI`.
3. **Macro regime filter (`ind.ema`, 100 bars):** Restricts entries to `close > EMA(100)`.
4. **Post-loss cooldown (`risk.cooldown`, 6 bars):** Pauses re-entries for 24 hours (`6` 4h bars) after a losing trade.

## Market & Timeframe

- **Instrument:** `bx-market:v2/BINANCE/SOLUSDT` (Spot, cash account, `10,000.00 USDT` starting balance)
- **Candle Series:** `bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider`
- **Sample Window:** `2025-01-01T00:00:00Z` to `2026-01-01T04:00:00Z` (**2,192 closed 4-hour bars** stamped at close)
- **Fee & Fill Model:** Binance default maker/taker fee schedule (`10 bps` spot), `barExecution: "ohlcPath"`, `barVolumeShare: 0.10`

## Entry, Sizing & Exit Rules

- **Long Entry (`act.order`):** Market buy (`onlyWhenFlat: true`) when `close > donchian:upper`, `ADX(14) >= 20`, `+DI > -DI`, `close > EMA(100)`, and `risk.cooldown` (`6` bars) is `ok`.
- **Position Sizing (`riskPercent`):** Risks `2.0%` of free quote balance against the `2.5 * ATR(14)` stop (`close - 2.5 * ATR(14)` via `ind.math`), capped at `60%` (`maxPercentOfBalance: 60`) of free USDT.
- **Protective Exit & Trail (`risk.exit`):**
  - Initial stop-loss: `2.5 * ATR(14)` below fill price (`anchor: "entry"`).
  - Take-profit target: `3.0R` above entry.
  - Trailing stop: activates at `+1.5R` unrealized profit, trailing `2.0 * ATR(14)` behind bar close.
- **Middle-Channel Cross Exit (`act.close`):** Flattens any open long position on bar close if price closes back below `donchian:middle`.

## How to Reproduce

All commands run from the repository root (tested on BYTEX Engine `1.0.1`, commit `1aa9c57`, with `.NET 10.0.405`).

### 1. Validate the strategy document

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/0xNexel-donchian-adx-breakout/strategy.json
```

### 2. Fetch public Binance Spot 4h data into `./catalog-sol-4h`

No exchange API key is required. Fetch the Binance `USDT` spot instrument definitions with the built-in CLI, download the 2,192 closed 4h bars (`2025-01-01T00:00:00Z` -> `2026-01-01T04:00:00Z`, stamped at bar close) to `solusdt-4h.csv`, and import into `./catalog-sol-4h`:

```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog-sol-4h --venue BINANCE --quote USDT
python -c "import urllib.request,json,csv; cur,end,rows=1735675200000,1767225600000,[];
while cur<=end:
 b=json.loads(urllib.request.urlopen(f'https://api.binance.com/api/v3/klines?symbol=SOLUSDT&interval=4h&startTime={cur}&endTime={end}&limit=1000').read());
 rows+=[[int(k[0])+14400000,k[1],k[2],k[3],k[4],k[5]] for k in b]; cur=int(b[-1][0])+14400000 if b else end+1
w=csv.writer(open('solusdt-4h.csv','w',newline='')); w.writerow(['timestamp','open','high','low','close','volume']); w.writerows(rows)"
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog-sol-4h --file solusdt-4h.csv --kind bars --instrument bx-market:v2/BINANCE/SOLUSDT --candle-series bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog-sol-4h
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/0xNexel-donchian-adx-breakout/strategy.json --catalog ./catalog-sol-4h
```

Dataset SHA-256 checksum (`solusdt-4h.csv`, 2,192 closed 4h bars):
- `solusdt-4h.csv`: `B70937DFBFCC623BA5E457BBEC384859E23790A92E94472DA36408D2AE559F86`

### 3. Run the backtest

```sh
dotnet run --project src/Bytex.Cli -- --log-level Warning backtest --config examples/community/0xNexel-donchian-adx-breakout/backtest.json --output ./reports
```

This writes `reports/0xNexel-donchian-adx-breakout/result.json`. Running the command twice produces identical outputs across all trading arrays, equity curves, and statistics (only `runStarted`, `runFinished`, and `elapsedSeconds` differ).

## Backtest Results (`SOLUSDT` 4h Spot, `USDT`)

| Metric | Value | Notes / Units |
| --- | --- | --- |
| Iterations | `2,192` | 4-hour bars (`2025-01-01` -> `2026-01-01`) |
| Orders | `98` | Total submitted/filled orders |
| Closed / Open Positions | `28 / 0` | Sample across full 12-month cycle (`0` open at end) |
| Win Rate | `28.57%` | `8` winners, `20` losers |
| Starting / Ending Balance | `10,000.00 / 8,979.94 USDT` | Cash account (quote `USDT`) |
| Net Realized PnL | `-1,020.06 USDT (-10.20%)` | Includes `185.49 USDT` total commissions (`10 bps` spot) |
| Profit Factor / Expectancy | `0.67 / -36.43 USDT` | Exact unrounded realized PnL `-1,020.05978084 USDT` |
| Max Drawdown | `2,156.46 USDT (20.20%)` | Marked across open equity |
| Sharpe / Sortino Ratio | `-0.71 / -1.10` | Annualized daily returns |
| Bounded Fills (`barVolumeShare`) | `0` (`0.10` cap) | Zero volume-constrained fills |

### Intra-Bar Assumption Sensitivity (`highFirst` vs `lowFirst`)

Re-running with `"barExecution": "highFirst"` and `"barExecution": "lowFirst"` yielded identical trading arrays (`orders`, `fills`, `positions`, `trades`, `equityCurves`, and `currencies`) to `ohlcPath` (`28` closed / `0` open positions, `28.57%` win rate, `8,979.94 USDT` ending balance, `20.20%` max drawdown), confirming zero intra-bar stop-vs-target ambiguity on these 4-hour bars.

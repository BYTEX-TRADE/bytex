# Aroon-OBV Regime Trend Follower (`0xNexel-aroon-obv-regime`)

An original Schema v2.0 trend-onset and volume-accumulation strategy for Binance Spot `ETHUSDT` on 4-hour bars, verified against BYTEX Engine `1.0.1` (commit `1aa9c57`).

## Trading Idea

Instead of reacting after a dual moving-average crossover has already lagged a move, this strategy detects fresh directional extremes via **Aroon (`ind.aroon`, 20 bars)** and gates entries on two structural confirmations:

1. **Macro trend filter (`ind.ema`, 50 bars):** Price close must sit strictly above the 50-bar EMA so entries align with the broader intermediate trend.
2. **Accumulation confirmation (`ind.obv` -> `ind.slope`, 5 bars):** On-Balance Volume slope must be strictly positive (`> 0`), filtering out low-conviction rallies lacking net positive volume flow.
3. **Fresh regime bounds:** `Aroon Up >= 75` and `Aroon Down <= 35` identifies a recent high without a simultaneous fresh breakdown low.

## Market & Timeframe

- **Instrument:** `bx-market:v2/BINANCE/ETHUSDT` (Spot, cash account, `10,000.00 USDT` starting balance)
- **Candle Series:** `bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider`
- **Sample Window:** `2025-01-01T00:00:00Z` to `2026-01-01T04:00:00Z` (**2,192 closed 4-hour bars** stamped at close)
- **Fee & Fill Model:** Binance default maker/taker fee schedule (`10 bps` spot), `barExecution: "ohlcPath"`, `barVolumeShare: 0.10`

## Entry, Sizing & Exit Rules

- **Long Entry (`act.order`):** Market buy (`onlyWhenFlat: true`) when `aroon:up >= 75`, `aroon:down <= 35`, `close > EMA(50)`, `slope(OBV, 5) > 0`, and `risk.cooldown` (`6 bars` / 24h after any losing trade) is clear.
- **Position Sizing (`riskPercent`):** Risks `2.0%` of free quote balance against the `2.0 * ATR(14)` stop distance (`close - 2.0 * ATR(14)` via `ind.math`), capped at `60%` (`maxPercentOfBalance: 60`) of free USDT.
- **Protective Exit & Trail (`risk.exit`):**
  - Initial stop-loss: `2.0 * ATR(14)` below fill price (`anchor: "entry"`).
  - Take-profit target: `2.5R` above entry.
  - Trailing stop: activates at `+1.2R` unrealized profit, trailing `2.0 * ATR(14)` behind bar close.
- **Early Regime-Flip Exit (`act.close`):** Flattens any open long position on bar close if `aroon:down` crosses above `aroon:up`.

## How to Reproduce

All commands run from the repository root (tested on BYTEX Engine `1.0.1`, commit `1aa9c57`, with `.NET 10.0.405`).

### 1. Validate the strategy document

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/0xNexel-aroon-obv-regime/strategy.json
```

### 2. Fetch public Binance Spot 4h data into `./catalog-eth-4h`

No exchange API key is required. Fetch the Binance `USDT` spot instrument definitions with the built-in CLI, download the 2,192 closed 4h bars (`2025-01-01T00:00:00Z` -> `2026-01-01T04:00:00Z`, stamped at bar close) to `ethusdt-4h.csv`, and import into `./catalog-eth-4h`:

```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog-eth-4h --venue BINANCE --quote USDT
python -c "import urllib.request,json,csv; cur,end,rows=1735675200000,1767225600000,[];
while cur<=end:
 b=json.loads(urllib.request.urlopen(f'https://api.binance.com/api/v3/klines?symbol=ETHUSDT&interval=4h&startTime={cur}&endTime={end}&limit=1000').read());
 rows+=[[int(k[0])+14400000,k[1],k[2],k[3],k[4],k[5]] for k in b]; cur=int(b[-1][0])+14400000 if b else end+1
w=csv.writer(open('ethusdt-4h.csv','w',newline='')); w.writerow(['timestamp','open','high','low','close','volume']); w.writerows(rows)"
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog-eth-4h --file ethusdt-4h.csv --kind bars --instrument bx-market:v2/BINANCE/ETHUSDT --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog-eth-4h
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/0xNexel-aroon-obv-regime/strategy.json --catalog ./catalog-eth-4h
```

Dataset SHA-256 checksum (`ethusdt-4h.csv`, 2,192 closed 4h bars):
- `ethusdt-4h.csv`: `689D1F30E418F22867DBDABF9C02C1B2CE4B150A681D1663E5988D8215A4D778`

### 3. Run the backtest

```sh
dotnet run --project src/Bytex.Cli -- --log-level Warning backtest --config examples/community/0xNexel-aroon-obv-regime/backtest.json --output ./reports
```

This writes `reports/0xNexel-aroon-obv-regime/result.json`. Running the command twice produces identical outputs across all trading arrays, equity curves, and statistics (only `runStarted`, `runFinished`, and `elapsedSeconds` differ).

## Backtest Results (`ETHUSDT` 4h Spot, `USDT`)

| Metric | Value | Notes / Units |
| --- | --- | --- |
| Iterations | `2,192` | 4-hour bars (`2025-01-01` -> `2026-01-01`) |
| Orders | `129` | Total submitted/filled orders |
| Closed / Open Positions | `41 / 0` | Sample > 30 closed trades (statistically meaningful) |
| Win Rate | `31.71%` | `13` winners, `28` losers |
| Starting / Ending Balance | `10,000.00 / 8,915.07 USDT` | Cash account (quote `USDT`) |
| Net Realized PnL | `-1,084.93 USDT (-10.85%)` | Includes `364.13 USDT` total commissions (`10 bps` spot) |
| Profit Factor / Expectancy | `0.77 / -26.46 USDT` | Exact unrounded realized PnL `-1,084.92632166 USDT` (gross pre-fee `-720.79 USDT`) |
| Max Drawdown | `2,449.77 USDT (24.47%)` | Marked across open equity |
| Sharpe / Sortino Ratio | `-0.51 / -0.78` | Annualized daily returns |
| Bounded Fills (`barVolumeShare`) | `0` (`0.10` cap) | Zero volume-constrained fills |

### Intra-Bar Assumption Sensitivity (`highFirst` vs `lowFirst`)

Re-running with `"barExecution": "highFirst"` and `"barExecution": "lowFirst"` yielded identical results to `ohlcPath` (`41` closed positions, `31.71%` win rate, `8,915.07 USDT` ending balance, `24.47%` max drawdown), confirming zero intra-bar stop-vs-target ambiguity on these 4-hour bars.

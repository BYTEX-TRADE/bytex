# Dual-DEMA Stochastics Pullback (`0xNexel-dema-stoch-pullback`)

An original Schema v2.0 low-lag trend pullback strategy for Binance Spot `BTCUSDT` on 4-hour bars, verified against BYTEX commit `a0e400c`.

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

All commands run from the repository root (tested on BYTEX commit `a0e400c` with `.NET 10.0.405`).

### 1. Validate the strategy document

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/0xNexel-dema-stoch-pullback/strategy.json
```

### 2. Fetch public Binance Spot 4h data into `./catalog-btc-4h`

```sh
dotnet run --project ../bytex-submissions/venue-load -- ./catalog-btc-4h spot bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider 2025-01-01T00:00:00Z 2026-01-01T00:00:00Z
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog-btc-4h
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/0xNexel-dema-stoch-pullback/strategy.json --catalog ./catalog-btc-4h
```

Dataset SHA-256 checksums (`catalog-btc-4h`):
- `bars/.../segments/5f24bbb677114f25af74c69b28ccdb6a.parquet`: `C1BABEF6082139689A624AEAD8FC3656A85A1D853D70A75DCF11E2C87DC0EC61`
- `instruments/bx-market%3Av2%2FBINANCE%2FBTCUSDT.json`: `841118638F0E002DCA9406B274CD8CBE1DF2FCA14CC6DB5526962E1A62FCAC58`

### 3. Run the backtest

```sh
dotnet run --project src/Bytex.Cli -- --log-level Warning backtest --config examples/community/0xNexel-dema-stoch-pullback/backtest.json --output ./reports
```

This writes `reports/0xNexel-dema-stoch-pullback/result.json`. Re-running produces identical results across all fills, orders, positions, equity curves, and metrics (only `runStarted`, `runFinished`, and `elapsedSeconds` differ).

## Backtest Results (`BTCUSDT` 4h Spot, `USDT`)

| Metric | Value | Notes / Units |
| --- | --- | --- |
| Iterations | `2,192` | 4-hour bars (`2025-01-01` -> `2026-01-01`) |
| Orders | `118` | Total submitted/filled orders |
| Closed / Open Positions | `32 / 1` | Sample > 30 closed trades; `0.07 BTC` open at window end |
| Win Rate | `25.00%` | `8` winners, `24` losers |
| Starting / Ending Cash | `10,000.00 / 3,844.23 USDT` | Note: `0.07 BTC` open spot position remains held (`totalPnl` reflects full mark-to-market) |
| Total PnL (`USDT`) | `-351.78 USDT (-3.52%)` | Realized `-382.64 USDT`, Unrealized `+30.86 USDT`, Fees `343.91 USDT` |
| Profit Factor / Expectancy | `0.76 / -11.78 USDT` | Includes `343.91 USDT` spot taker commissions (`10 bps`) |
| Max Drawdown | `699.85 USDT (6.82%)` | Marked across open equity |
| Sharpe / Sortino Ratio | `-0.35 / -0.47` | Annualized daily returns |
| Bounded Fills (`barVolumeShare`) | `0` (`0.10` cap) | Zero volume-constrained fills |

### Intra-Bar Assumption Sensitivity (`highFirst` vs `lowFirst`)

Re-running with `"barExecution": "highFirst"` and `"barExecution": "lowFirst"` yielded identical outcomes to `ohlcPath` (`32` closed / `1` open position, `-351.78 USDT (-3.52%)` total PnL, `6.82%` max drawdown), confirming zero intra-bar stop-vs-target ambiguity on these 4-hour bars.

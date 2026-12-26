# Linear-Regression Fit-Quality Gated Keltner Breakout Trail

**Author:** `Seraphimchyk`
**Format:** BYTEX Strategy Document v2.0 (`strategy.json`, zero custom code required)
**Engine revision:** `0cc833d` (BYTEX Engine 1.0.1)
**Market & timeframe:** Binance Spot `BTCUSDT` (`bx-market:v2/BINANCE/BTCUSDT`), 4-hour closed candles (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`)
**Test window:** `2024-01-01T00:00:00Z` to `2026-01-01T00:00:00Z` (4,386 real 4h bars)

---

## Trading Idea

Standard moving-average or channel breakout strategies suffer in sideways markets because a positive slope alone cannot distinguish an orderly trend from noisy chop. BYTEX's built-in `ind.linreg` exposes both the least-squares `slope` and `rSquared` (coefficient of determination, 0–1) specifically to measure how well a straight trend explains recent price action.

This long-only spot strategy combines four complementary elements in a two-phase (`entry` ↔ `manage`) V2 document graph:

1. **Statistical Trend-Quality Regime (`ind.linreg`, period `48` = 8 days):** requires both `slope > 0` and `rSquared >= 0.25`, rejecting erratic sideways chop where a linear trend has low explanatory power.
2. **Volatility-Normalized Breakout Trigger (`ind.keltner`, period `20`, `k = 1.5`, `atrPeriod = 14`):** enters when the bar close crosses above `kc:upper` (`cond.cross`, `confirm: barClose`), confirming directional expansion above normal ATR volatility.
3. **Volume Participation Filter (`ind.mfi`, period `14`):** requires `mfi > 50` so breakouts are backed by net positive volume-weighted money flow rather than thin-volume spikes.
4. **Risk-First Sizing, Discipline & Convex Exit:**
   - **Risk discipline gates:** `risk.cooldown` (3 bars = 12 hours after a losing trade) and `risk.dailyLoss` (3% of free quote balance realized loss cap per UTC day).
   - **Position sizing (`act.order`):** `riskPercent = 1.5%` of free balance risked to `close - 2.5 × ATR(14)`, bounded by `maxPercentOfBalance = 50%` (prevents excessive concentration during compressed-ATR regimes).
   - **Uncapped right-tail exit (`risk.exit`):** initial protective stop at `entry - 2.5 × ATR(14)`, no fixed profit target (`target.unit = none`), and an ATR trailing stop (`2.5 × ATR(14)` behind close) activating once the position reaches `+1.0R` in profit.

---

## Fees, Balances & Fill Assumptions

- **Venue / Account:** `BINANCE` Cash account, starting balance **`100,000.00 USDT`** (`0 BTC`).
- **Instrument (`instrument.json`):** Binance Spot `BTCUSDT`, `pricePrecision = 2` (`0.01 USDT`), `sizePrecision = 5` (`0.00001 BTC`), `minQuantity = 0.00001 BTC`, `minNotional = 5 USDT`.
- **Commissions:** `0.10%` maker and `0.10%` taker (`0.001` — standard Binance Spot VIP0 fee tier, paid in USDT).
- **Bar fills:** Default BYTEX Engine 1.0.1 simulated cash venue bar execution (no random slippage seed required; 100% deterministic replay).

---

## Reproducing the Data and Backtest

All commands run from the **repository root** (`BYTEX-TRADE/bytex`):

### 1. Download the public Binance Spot dataset (no API key required)

```bash
python examples/community/seraphimchyk-linreg-keltner-trail/fetch_data.py \
  --out ./btcusdt_4h_2024_2025.csv
```

Expected output:
- **Bars:** `4,386` closed 4h candles (`2024-01-01T04:00:00Z` through `2026-01-01T00:00:00Z` close timestamps)
- **CSV SHA-256:** `2eb5068247d2e4c47d8640dca8e45cb5db4e39883d90eaa7f928032b6a830bdd`

### 2. Build the local Parquet catalog

```bash
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog-btcusdt-4h \
  --file examples/community/seraphimchyk-linreg-keltner-trail/instrument.json

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-btcusdt-4h \
  --file ./btcusdt_4h_2024_2025.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
```

### 3. Validate the strategy document (same validator as CI)

```bash
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/seraphimchyk-linreg-keltner-trail/strategy.json

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/seraphimchyk-linreg-keltner-trail/strategy.json \
  --catalog ./catalog-btcusdt-4h
```

Expected output: `Linear-Regression Fit-Quality Gated Keltner Breakout Trail: valid (0 warnings)`.

### 4. Run the backtest and verify accounting & determinism

```bash
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/seraphimchyk-linreg-keltner-trail/backtest.json \
  --output ./reports

python examples/community/seraphimchyk-linreg-keltner-trail/verify_backtest.py \
  ./reports/seraphimchyk-linreg-keltner-trail-2024-2025/result.json \
  --compare examples/community/seraphimchyk-linreg-keltner-trail/result.json
```

---

## Verifiable Backtest Results (`result.json`)

All monetary figures are denominated in **USDT** (quote currency); `BTC` ending balance is `0.00000 BTC` (all 27 positions closed).

| Metric | Value | Units |
| --- | ---: | --- |
| Bars processed (`iterations`) | `4,386` | 4h bars |
| Total orders (`totalOrders`) | `54` | orders |
| Total fills (`fills.length`) | `54` | fills |
| Closed positions (`closedPositions`) | `27` (0 open) | positions |
| Win rate (`winRate`) | `48.15%` (`13` winners / `14` losers) | % |
| Starting balance | `100,000.00000000` | USDT |
| Ending balance | `106,787.32947244` | USDT |
| Net realized P&L (`realizedPnl`) | `+6,787.32947244` (`+6.79%`) | USDT |
| Total commissions (`totalCommissions`) | `2,736.91068216` | USDT |
| Maximum drawdown (`maxDrawdown`) | `11,037.48884308` (`9.37%`) | USDT |
| Profit factor (`profitFactor`) | `1.3303` | ratio |
| Expectancy (`expectancy`) | `+251.38` | USDT / trade |
| Average winner / Average loser | `+2,102.97` / `-1,467.95` | USDT |
| Largest winner / Largest loser | `+9,533.98` / `-1,768.36` | USDT |
| Sharpe / Sortino ratio | `0.36` / `0.62` | ratio |
| Independent fill-accounting discrepancy | `0.00000000` | USDT |

### Year-by-Year Breakdown (UTC Close Year)

| Year | Closed Positions | Winners / Losers | Win Rate | Realized P&L (USDT) |
| --- | ---: | ---: | ---: | ---: |
| 2024 | 14 | 7 / 7 | 50.0% | `+14,072.98` |
| 2025 | 13 | 6 / 7 | 46.2% | `-7,285.65` |
| **Total** | **27** | **13 / 14** | **48.1%** | **`+6,787.33`** |

### Honest Limitations

- **Regime sensitivity:** As the 2024 vs 2025 split shows, an uncapped breakout trend-follower profits strongly during sustained directional expansions (2024: `+14,072.98 USDT`, including a 22-day `+9,533.98 USDT` trend capture) and experiences controlled drag during choppy, mean-reverting regimes (2025: `-7,285.65 USDT`, max peak-to-trough drawdown `9.37%`).
- **Bar-level execution:** Backtesting on 4h OHLCV candles does not model intra-bar order-book liquidity or latency slippage; live deployment should be evaluated in sandbox mode with live order-book matching first.
- **No parameter grid fitting:** Parameters were chosen from standard domain lookbacks (8-day regression, 20-bar Keltner, 14-bar ATR/MFI, 1.5% risk cap) rather than optimized to maximize 2025 holdout return.

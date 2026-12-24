# Daily Ichimoku Cloud Regime + MFI Tenkan Reclaim (JSON V2 Document)

An original long-only daily spot trend-pullback strategy written in BYTEX Engine's declarative **V2 Strategy Document** format (`strategy.json`, validated with **0 warnings** both standalone and `--catalog`), tested on **nearly six full years** of real daily Binance `BTCUSDT` spot candles (`2021-01-01` to `2026-12-01`).

> **AI disclosure:** Designed, built, and verified with AI assistance. All indicator and risk parameters were frozen upfront at textbook defaults (no parameter sweep or grid optimization).

---

## Trading Idea & Rules

High-frequency spot strategies on crypto are heavily eroded by taker fees and intra-day chop. This declarative V2 graph tests a low-turnover macro hypothesis across multiple full Bitcoin market cycles (including the 2022 bear market and 2023–2026 expansions):

- **Market & Timeframe:** `bx-market:v2/BINANCE/BTCUSDT` (spot), daily candles (`bx-candle:v2/BINANCE/BTCUSDT/day/1/last/provider`).
- **Indicators (frozen textbook defaults):**
  - `ind.ichimoku(9, 26, 52)` — uses the current-bar cloud (`cloudTop`, `cloudBottom`) and Tenkan-sen (`conversion`), not the forward-shifted spans.
  - `ind.mfi(14)` — volume-weighted Money Flow Index to confirm buying participation.
  - `ind.atr(14)` — volatility buffer for stops and trailing exits.
- **Entry Conditions (`cond.all`, evaluated on daily bar close while flat):**
  1. **Bullish macro regime:** `close > ichimoku.cloudTop` (stays flat through prolonged bear markets).
  2. **Pullback reclaim:** `close` crosses **above** `ichimoku.conversion` (Tenkan-sen reclaim on bar close).
  3. **Volume-backed demand:** `MFI(14) > 45`.
  4. **Post-exit cooldown:** `risk.cooldown` (`3` daily bars after any closed position).
- **Position Sizing & Risk Management (`act.order` + `risk.exit`):**
  - **Sizing:** `riskPercent: 2%` of equity risked to the initial stop (`ichimoku.cloudBottom - 0.5 * ATR(14)`), spot long-only (`onlyWhenFlat: true`).
  - **Profit target:** None (`target.unit: "none"`) so macro trends can run uncapped.
  - **Trailing stop:** Activates at `+1.5R` and trails `2.5 * ATR(14)` behind the daily close without loosening.
  - **End-of-run cleanup:** `closePositionsAtEnd: true`.

---

## Dataset & Exact Reproduction

- **Engine commit:** `0cc833d` (`v1.0.1`), `.NET SDK 10.0.405`
- **Dataset:** Public Binance spot `BTCUSDT` `1d` klines from `2021-01-01T00:00:00Z` to `2026-12-01T00:00:00Z` (`2,160` daily bars, close-stamped in UTC milliseconds).
- **Acquisition script:** `fetch_data.py` (reads public `https://data-api.binance.vision/api/v3/klines`, no API key required).
- **Verified CSV SHA-256:** `966811fdb3d95e9f121b64d596e679c5843528a428c07046621cf2f51b325ba9`
- **Account & Fee Assumptions:** Cash spot account starting at `100,000.00 USDT`, `0.001` (`10 bps`) maker and taker fees, `ohlcPath` bar execution.

### Commands (from repository root)

```bash
# 1. Fetch the exact historical dataset and verify SHA-256
python examples/community/mihnof-daily-ichimoku-mfi-pullback/fetch_data.py ./btcusdt-1d-2021-2026.csv

# 2. Prepare and verify the local Parquet catalog
dotnet run --configuration Release --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file examples/community/mihnof-daily-ichimoku-mfi-pullback/instrument-btcusdt.json

dotnet run --configuration Release --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./btcusdt-1d-2021-2026.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/day/1/last/provider \
  --timestamp-format unix_ms

dotnet run --configuration Release --project src/Bytex.Cli -- catalog check --path ./catalog

# 3. Validate the V2 strategy document (standalone and against the catalog)
dotnet run --configuration Release --project src/Bytex.Cli -- documents validate \
  --document examples/community/mihnof-daily-ichimoku-mfi-pullback/strategy.json \
  --catalog ./catalog

# 4. Run the backtest (writes ./reports/mihnof-daily-ichimoku-mfi-pullback-btcusdt-1d/result.json)
dotnet run --configuration Release --project src/Bytex.Cli -- backtest \
  --config examples/community/mihnof-daily-ichimoku-mfi-pullback/backtest.json \
  --output ./reports
```

---

## Reported Figures (`result.json`)

Verified bit-for-bit identical across two independent backtest runs (excluding wall-clock run timestamps):

| Metric | Value | Units |
| --- | ---: | --- |
| Starting balance | `100,000.00` | `USDT` |
| Ending balance | `106,327.30` | `USDT` |
| Net realized PnL | `+6,327.30` (`+6.33%`) | `USDT` |
| Total commissions (`10 bps` taker) | `325.57` | `USDT` |
| Maximum drawdown | `7,424.54` (`6.53%`) | `USDT` |
| Orders / Fills | `22` / `22` | count |
| Closed positions (open at end) | `11` (`0`) | count |
| Win rate (winners / losers) | `54.5%` (`6` / `5`) | % |
| Average winner / Average loser | `+3,263.28` / `-2,650.47` | `USDT` |
| Largest winner / Largest loser | `+5,009.60` / `-3,215.87` | `USDT` |
| Profit factor | `1.48` | ratio |
| Sharpe / Sortino | `0.26` / `0.38` | ratio |
| Average holding duration | `94.0` (`8,121,600 s`) | days |

### Candid Limitations & Analysis

1. **Low-turnover fee efficiency:** Across nearly six years of daily data, total commissions were only `325.57 USDT` (`0.33%` of starting equity), showing how moving to daily macro signals eliminates the fee drag seen on intraday crypto strategies.
2. **Conservative capital deployment & small sample:** Because the initial stop sits below `ichimoku.cloudBottom` (often 10–18% below entry on daily BTC), risking `2%` of equity deploys roughly 12–20% of available cash per trade. That kept maximum drawdown to **`6.53%`** through the 2022–2026 cycles, but also produced a modest `+6.33%` unlevered return and only **`11` trades** — too small a trade count to claim statistical significance on a single asset without multi-asset testing.

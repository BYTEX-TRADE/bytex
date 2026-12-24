# Volatility-Targeted Bollinger/Keltner Squeeze Breakout (C# `IPlugin`)

An original long-only spot C# strategy for BYTEX Engine (`v1.0.1`) testing a textbook volatility-compression breakout hypothesis with **fixed-fractional ATR position sizing**, a **ratcheting Chandelier trailing stop**, and a **stalled-breakout time stop** on two full years of real hourly Binance `BTCUSDT` spot candles (`2025-01-01` to `2026-12-01`).

> **AI disclosure:** Designed, implemented, and verified with AI assistance. All parameters were frozen upfront at textbook defaults without grid-search tuning, and the negative net return under 10 bps spot taker fees is reported candidly below.

---

## Trading Idea & Mechanics

Volatility clusters and mean-reverts: quiet consolidation periods often precede directional expansion. The strategy models this as a deterministic state machine in pure fixed-point `decimal` arithmetic (zero `double`/`float` math):

- **Market & Timeframe:** `bx-market:v2/BINANCE/BTCUSDT` (spot), 1-hour candles (`bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider`).
- **Indicators (frozen textbook defaults):**
  - `BollingerBands(20, 2.0)` and `KeltnerChannel(20, 1.5, 20)` for squeeze detection (`BB.Upper < KC.Upper && BB.Lower > KC.Lower`).
  - `DonchianChannel(20, excludeCurrent: true)` for breakout confirmation without current-bar lookahead.
  - `ExponentialMovingAverage(50)` for trend direction filter.
  - `AverageTrueRange(14)` for stop distance and volatility-targeted sizing.
  - `SimpleMovingAverage(20)` on bar volume for participation confirmation.
- **Entry Rules (Long-only spot, flat account, cooldown expired):**
  1. At least `3` consecutive bars in a Bollinger-inside-Keltner squeeze, followed by squeeze release within the last `6` bars.
  2. Close breaks above prior `Donchian(20, excludeCurrent: true).Upper`.
  3. Close is above `EMA(50)`.
  4. Bar volume is at least `1.25x` its 20-bar simple moving average.
- **Position Sizing (Fixed-Fractional Risk + Notional Cap):**
  - Reads real-time free quote balance from `Cache.AccountForVenue(venue).BalanceFree(CostCurrency)`.
  - Initial stop distance: `2.0 * ATR(14)`.
  - Risk-targeted quantity: `(0.015 * freeQuote) / (2.0 * ATR(14))` (risks at most `1.5%` of free quote equity to the initial stop).
  - Capped at `50%` of free quote equity (`0.50 * freeQuote / close`) and quantized downward with `instrument.MakeQuantity(rawQty, roundDown: true)`.
- **Exit & Risk Rules (checked in order on bar close):**
  1. **Ratcheting Chandelier Stop:** Initial stop at `entryClose - 2.0 * ATR`, trailed strictly upward to `max(activeStop, highestCloseSinceEntry - 2.5 * ATR)`. Triggers when `bar.Low <= activeStop` or `bar.Close <= activeStop`.
  2. **Stalled-Breakout Time Stop:** If held for `48` bars (2 days) and price has not reached `+1R` (`entryPrice + initialStopDistance`), exit to release capital from failed breakouts.
  3. **Post-Exit Cooldown:** `6` bars after any exit before re-entry is allowed.
  4. **End-of-Run Cleanup:** `closePositionsAtEnd: true` closes any residual position deterministically.

---

## Dataset & Exact Reproduction

- **Engine commit:** `0cc833d` (`v1.0.1`), `.NET SDK 10.0.405`
- **Dataset:** Public Binance spot `BTCUSDT` `1h` klines from `2025-01-01T00:00:00Z` to `2026-12-01T00:00:00Z` (`16,776` hourly bars, close-stamped in UTC milliseconds).
- **Acquisition script:** `fetch_data.py` (reads public `https://data-api.binance.vision/api/v3/klines`, no API key required).
- **Verified CSV SHA-256:** `fca213edd8ceb95d0370060b6112bf5016208a067ec44b117d69ea188b7f6706`
- **Account & Fee Assumptions:** Cash spot account starting at `100,000.00 USDT` (`0 BTC`), `0.001` (`10 bps`) maker and taker fees, `ohlcPath` bar execution.

### Commands (from repository root)

```bash
# 1. Fetch the exact historical dataset and verify SHA-256
python examples/community/mihnof-squeeze-vol-target/fetch_data.py ./btcusdt-1h-2025-2026.csv

# 2. Build the C# strategy plugin and place it in ./plugins/
dotnet build examples/community/mihnof-squeeze-vol-target/MihnofSqueezeVolTarget.csproj --configuration Release
mkdir -p ./plugins/mihnof-squeeze-vol-target
cp examples/community/mihnof-squeeze-vol-target/bin/Release/net10.0/MihnofSqueezeVolTarget.dll ./plugins/mihnof-squeeze-vol-target/

# 3. Prepare and verify the local Parquet catalog
dotnet run --configuration Release --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file examples/community/mihnof-squeeze-vol-target/instrument-btcusdt.json

dotnet run --configuration Release --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./btcusdt-1h-2025-2026.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms

dotnet run --configuration Release --project src/Bytex.Cli -- catalog check --path ./catalog

# 4. Run the backtest (writes ./reports/mihnof-squeeze-vol-target-btcusdt-1h/result.json)
dotnet run --configuration Release --project src/Bytex.Cli -- \
  --plugins ./plugins \
  backtest \
  --config examples/community/mihnof-squeeze-vol-target/backtest.json \
  --output ./reports
```

---

## Reported Figures (`result.json`)

Figures below come directly from the committed `result.json` (and were verified to match bit-for-bit across two independent backtest runs for all orders, fills, positions, equity curves, and currency statistics):

| Metric | Value | Units |
| --- | ---: | --- |
| Starting balance | `100,000.00` | `USDT` |
| Ending balance | `78,714.72` | `USDT` |
| Net realized PnL | `-21,285.28` (`-21.29%`) | `USDT` |
| Total commissions (`10 bps` taker) | `7,311.69` | `USDT` |
| Maximum drawdown | `23,641.94` (`23.10%`) | `USDT` |
| Orders / Fills | `158` / `158` | count |
| Closed positions (open at end) | `79` (`0`) | count |
| Win rate (winners / losers) | `25.3%` (`20` / `59`) | % |
| Average winner / Average loser | `+658.04` / `-583.83` | `USDT` |
| Largest winner / Largest loser | `+2,969.90` / `-1,681.61` | `USDT` |
| Profit factor | `0.38` | ratio |
| Sharpe / Sortino | `-2.03` / `-2.49` | ratio |
| Average holding duration | `13.8` (`49,625 s`) | hours |

### Candid Diagnostic Notes

1. **Risk sizing held as designed:** Every trade targeted `1.5%` equity risk to the initial `2.0 * ATR` stop; the largest single realized loss across 79 trades was `-1,681.61 USDT` (~`1.68%` of initial equity, including fees and intra-bar gap slippage), while the largest winner reached `+2,969.90 USDT`.
2. **Why frozen 1h squeeze breakouts underperformed on spot `BTCUSDT`:**
   - Round-trip taker fees (`20 bps` per trade) consumed **`7,311.69 USDT`** — **34.4%** of the total net loss (`-21,285.28 USDT`).
   - On 1h crypto bars, Donchian upside breakouts immediately after low-volatility compression frequently wick through stops before trending (`25.3%` win rate), and the `2.5 * ATR` Chandelier trail plus 48h time-stop exited too early for the winners (`+658 USDT` average) to overcome the low hit rate.
   - Moving this hypothesis to higher timeframes (4h/1d) or maker-limit breakout retests would be the natural next research step; parameters were intentionally kept frozen here rather than curve-fitted to the 2025–2026 sample.

# FundingCarryReversion (C# Plugin Strategy)

**Author:** `buibuibui9527`  
**Engine Release / Commit:** BYTEX Engine `v1.0.1` (`1aa9c57`)  
**Market:** `bx-market:v2/OKX/BTC-USDT-SWAP` (OKX linear USDT-margined perpetual swap)  
**Inputs:** 1-hour closed OHLCV bars (`bx-candle:v2/OKX/BTC-USDT-SWAP/hour/1/last/provider`) + 8-hour realized perpetual funding rates (`dataKind: "funding"`)

---

## Trading Idea

Perpetual futures contracts periodically transfer funding between long and short holders to tether the perpetual price to spot. When speculative positioning becomes crowded in one direction during a short-term price stretch, traders on the crowded side pay elevated 8-hour funding while becoming vulnerable to mean reversion.

Blindly fading every extreme funding print can be run over during sustained macro trends. `FundingCarryReversionStrategy` therefore combines **three orthogonal signals**—all computed in pure `decimal` arithmetic (including a `decimal` Newton-Raphson square root, with zero `double`/`float` types in signal or sizing logic):

1. **Macro Trend Regime Filter (`EMA(24)` vs `EMA(200)` on 1h bars)**  
   - Bearish macro regime (`EMA(24) < EMA(200)`): only takes contrarian **short** entries into crowded positive-funding short squeezes.  
   - Bullish macro regime (`EMA(24) > EMA(200)`): only takes contrarian **long** entries into crowded negative-funding liquidation flushes.
2. **Perpetual Funding Crowding (`SubscribeFundingRates` / `OnFundingRate`)**  
   - Maintains a rolling window of the last `21` 8-hour realized funding settlements (~7 days) and computes the exact `decimal` rolling z-score.  
   - Triggers when `|funding| >= minAbsFundingRate` (`0.00004` = 0.4 bps/8h) **and** either `|zScore| >= 1.0` or `|funding| >= extremeFundingRate` (`0.00009` = 0.9 bps/8h, near OKX's 1.0 bp baseline cap).
3. **Intraday Price Exhaustion & Volatility Gate (`RSI(14)`, `ATR(14)`)**  
   - Short entry requires `RSI(14) >= 58` and `(Close - EMA(24)) / ATR(14) >= 0.30`.  
   - Long entry requires `RSI(14) <= 42` and `(Close - EMA(24)) / ATR(14) <= -0.30`.  
   - Skips dead-flat chop (`ATR / Close < 0.0015`) and extreme shock candles (`ATR / Close > 0.045`).

---

## Position Sizing, Exits & Risk Rules

- **Volatility-Targeted Sizing:** Sizes each entry to risk `1.5%` of current USDT account equity (`balance + unrealizedPnl`) across the `2.0 * ATR(14)` stop distance, capped at `1.50x` notional leverage and quantized cleanly to `Instrument.SizeIncrement` (`0.0001 BTC`).
- **Exchange-Native Protective Stop:** Immediately upon entry fill (`OnOrderFilled`), submits a `reduceOnly` `StopMarket` order (`tag: PROTECTIVE_STOP`) at `entryPrice ± 2.0 * entryAtr` so intrabar `ohlcPath` execution enforces stop-losses realistically between hourly closes.
- **Take-Profit & Carry-Normalization Exits:**
  - **ATR Target:** Closes when favorable move reaches `3.5 * entryAtr`.
  - **Funding-Normalization Lock-In:** After holding at least `8` hours (allowing at least one 8-hour funding settlement), closes if funding normalizes within `±0.00002` **and** favorable move is at least `1.25 * entryAtr`.
  - **Time Stop:** Forces exit after `96` hours (`4` days) so capital does not stagnate in a regime change.
- **Post-Exit Cooldown:** Waits `4` bars after any position close before allowing a new entry.
- **Portfolio Drawdown Circuit Breaker:** Tracks account USDT equity high-water mark and halts new entries if drawdown reaches `10%`.
- **Restart Safety (`OnSave` / `OnLoad`):** Persists the rolling funding window, active stop client order ID, entry metadata, cooldown counter, and drawdown high-water mark to UTF-8 JSON bytes.

---

## Dataset & Provenance

All data comes directly from **OKX's public unauthenticated REST API** via BYTEX's built-in `OkxInstrumentProvider` and `OkxHistory` (no API keys or paid subscription required):

- **Instrument:** `bx-market:v2/OKX/BTC-USDT-SWAP` (loaded live with OKX's real margin tiers and `0.0002` maker / `0.0005` taker fees)
- **Fixed Closed Window:** `2026-09-25T00:00:00Z` to `2026-12-20T00:00:00Z` (85 days)
- **Records Archived:** `2,066` closed 1-hour bars + `259` realized 8-hour funding settlements (`pos=206`, `neg=53`, `min=-0.000107`, `avg=0.000038`, `max=0.000100`)
- **Snapshot SHA-256 Revision (`ArchiveSnapshot`):** `A25841B47DF3A0402641505D5B8248AA99DDCBD33446B1FE307575D2706D1E10`

> Note: OKX retains roughly 95 days of historical funding settlements on `/api/v5/public/funding-rate-history`. The fixed window above (`2026-09-25` to `2026-12-20`) lies cleanly within OKX's retention window at submission time (`2026-12-22`). If reproduced after OKX ages out older settlements, pass an updated `--start` / `--end` window to the fetcher tool.

---

## How to Build, Test & Reproduce

Run all commands from the **repository root**:

### 1. Build the C# strategy plugin

```sh
dotnet build examples/community/buibuibui9527-funding-carry-reversion/FundingCarryReversion.csproj -c Release
```

### 2. Run the strategy unit test suite (5 xUnit tests)

```sh
dotnet test examples/community/buibuibui9527-funding-carry-reversion/tests/FundingCarryReversion.Tests.csproj -c Release
```

### 3. Download the public OKX archive and create an immutable snapshot

```sh
dotnet run --project examples/community/buibuibui9527-funding-carry-reversion/tool/FetchOkxFundingCatalog.csproj -c Release -- \
  --output ./catalog-okx-funding-raw \
  --snapshot ./catalog-okx-funding \
  --start 2026-09-25T00:00:00Z \
  --end 2026-12-20T00:00:00Z
```

### 4. Execute the backtest via the BYTEX CLI

```sh
dotnet run --project src/Bytex.Cli --configuration Release -- \
  --plugins examples/community/buibuibui9527-funding-carry-reversion/bin/Release/net10.0 \
  backtest \
  --config examples/community/buibuibui9527-funding-carry-reversion/backtest.json \
  --output ./reports
```

The Engine writes `reports/buibuibui9527-funding-carry-reversion/result.json`. Re-running the command produces identical fills, funding settlements, ending balance, and drawdown (verified across two independent runs).

---

## Reported Results (`result.json`)

All monetary metrics are denominated in **USDT** (`MarginAccount`, `omsType: "netting"`, `startingBalances: ["10000 USDT"]`, `defaultLeverage: 3`, `barExecution: "ohlcPath"`, `fillModelSeed: 42`, OKX instrument fees `0.02%` maker / `0.05%` taker, `closePositionsAtEnd: true`):

| Metric | Value | Units |
| --- | ---: | --- |
| Backtest Window | `2026-09-25T00:00:00Z` -> `2026-12-20T01:00:00Z` | UTC |
| Events Processed | `2,325` (`2,066` bars + `259` funding updates) | elements |
| Total Orders | `32` (entries, exits, reduce-only protective stops) | orders |
| Total Fills | `26` | fills |
| Closed Positions | `13` (`12` short, `1` long; `0` open at end) | positions |
| Win Rate | `46.15%` (`6` winners / `7` losers) | percent |
| Starting Balance | `10,000.00` | USDT |
| Ending Balance | `10,069.31` (`10069.31109077`) | USDT |
| Net Total PnL | `+69.31` (`+0.69%`) | USDT (%) |
| Total Commissions Paid | `155.58` (`155.57720114`) | USDT |
| Realized Funding Settlements | `31` settlements, net **`+27.72`** (`+27.71727191`) | USDT |
| Maximum Drawdown | `643.44` (`6.28%`) | USDT (%) |
| Sharpe / Sortino Ratio | `0.23` / `0.40` | annualized |
| Profit Factor / Expectancy | `1.04` / `+3.20` | ratio / USDT |
| Liquidations / Strategy Faults | `0` / `0` | count |
| Simulator Capabilities Applied | `funding` | BYTEX engine report |

During this 85-day window, `BTC-USDT-SWAP` fell from ~$81,000 to ~$45,500 (~`-44%`). By aligning contrarian funding-carry entries with the macro EMA regime and enforcing ATR-scaled stops, the strategy finished modestly positive net of `155.58 USDT` in taker fees while collecting `+27.72 USDT` across `31` real 8-hour funding settlements with zero liquidations.

---

## Known Limitations & Failure Modes

- **Bar-Level Execution Model:** Backtesting on 1-hour `ohlcPath` bars with `probSlippage: 0` cannot model tick-level spread widening or adverse order-book slippage during violent liquidation cascades; live deployment should test limit-maker entries or non-zero slippage assumptions.
- **V-Shaped Macro Reversals:** The `EMA(200)` macro filter lags sharp regime pivots; during a V-shaped reversal from bear to bull, early shorts into positive funding can stop out before the macro EMA flips.
- **Compressed Funding Regimes:** In prolonged low-volatility sideways markets where funding hovers near zero, the strategy stays flat by design and produces few trades.
- **Single-Instrument Sample:** This submission evaluates `BTC-USDT-SWAP` over an 85-day window (`13` closed trades) bounded by OKX's ~95-day public funding history retention; statistical confidence requires multi-instrument and longer-horizon walk-forward testing before live capital allocation.

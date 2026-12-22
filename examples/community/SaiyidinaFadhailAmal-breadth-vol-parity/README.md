# Cross-Sectional Breadth-Gated Volatility-Parity Rotation

- **Author:** `@SaiyidinaFadhailAmal`
- **Format:** Native C# `Strategy<BreadthVolParityConfig>` plugin (`BreadthVolParity.Strategy`) with `OnSave()` / `OnLoad()` state persistence and xUnit test suite (`BreadthVolParity.Strategy.Tests`)
- **Engine baseline:** `BYTEX-TRADE/bytex` commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (Engine `1.0.1`, `.NET 10`)
- **Universe & timeframe:** 6 liquid `BINANCE` Spot majors (`BTCUSDT`, `ETHUSDT`, `SOLUSDT`, `BNBUSDT`, `XRPUSDT`, `LINKUSDT`), synchronized `4h` completed bars (`38,340` real bars total: `6,390` per asset, `2024-01-01T04:00:00Z` to `2026-12-01T00:00:00Z`)
- **Account model:** Spot Cash account, `100,000 USDT` starting balance (`0` coin inventory, so 100% of reported P&L and drawdown comes strictly from strategy allocations)

---

## 1. Trading Idea

Single-asset crypto trend strategies suffer from two structural vulnerabilities: (1) prolonged single-coin consolidation or drawdowns while leadership rotates elsewhere, and (2) severe left-tail crashes during correlated bear markets. Conversely, naive equal-weight multi-asset rotation over-allocates risk to the highest-volatility altcoins and burns significant commissions chasing small weight drifts.

This strategy implements a **Cross-Sectional Breadth-Gated Volatility-Parity Rotation** framework in pure fixed-point `decimal` C# (zero `double`/`float` arithmetic, using `Bytex.Indicators.DecimalMath.Sqrt`):

1. **Synchronized Multi-Asset Timestamp Barrier:** Subscribes to all 6 spot series and ignores forming bar revisions (`bar.IsRevision`). Cross-sectional scoring and rebalancing run only once all 6 instruments have closed the identical bar timestamp, preventing stale-quote skew or partial-bar lookahead.
2. **Risk-Adjusted Cross-Sectional Momentum:** Every `12` synchronized `4h` bars (`48h` cadence), each asset `i` is qualified as trend-positive iff `Close_i > EMA(120)_i` and `120`-bar return `mom_i > 0`. Realized daily volatility is computed in pure `decimal` over the trailing `60` bars (`10` days):

   ```text
   dailyVol_i = max(DecimalMath.Sqrt(mean(r^2, last 60 bars)) * DecimalMath.Sqrt(6), 0.005)
   score_i    = mom_i / dailyVol_i
   ```

3. **Market-Breadth Crash Shield:** Let `breadth = (# trend-positive assets) / 6`. When `breadth < 0.50` (fewer than 3 of 6 majors in uptrend), target weights drop to `0%` (**100% USDT cash**) to preserve capital during correlated crypto bear phases.
4. **Inverse-Volatility Parity & Moreira–Muir Target-Volatility Scaling:** When `breadth >= 0.50`, the top `K = 3` trend-positive leaders (deterministic tie-break by canonical `MarketKey`) are weighted proportionally to `1 / dailyVol_i`, scaled by `min(0.95, 0.035 / portfolioDailyVol)` (conservative correlation-1 portfolio vol bound), and individually capped at `40%` of equity.
5. **Fee-Aware Rebalance Deadband Hysteresis & Sells-First Execution:** Rebalance trims/adds smaller than `5%` of portfolio equity (`DeadbandWeight = 0.05`) are suppressed to eliminate fee churn, while full exits (`targetWeight = 0`) always bypass the deadband. Sells execute before buys (`OnOrderFilled` queues pending buys if sells settle asynchronously under non-zero latency) with a `0.996` fee safety buffer so orders never reject on cash exhaustion.
6. **Restart-Safe Portfolio Drawdown Throttle:** Tracks peak mark-to-market equity across all 6 holdings + USDT cash. When portfolio drawdown reaches `8.0%`, gross exposure is halved (`0.50x`) until drawdown recovers below `4.0%` (hysteresis). Peak equity, throttle state, and rebalance cadence persist via `OnSave()` / `OnLoad()` (`CultureInfo.InvariantCulture`).

---

## 2. Entry, Exit & Risk Rules

| Component | Rule / Configuration |
| --- | --- |
| **Universe & cadence** | 6 Binance Spot pairs (`BTC`, `ETH`, `SOL`, `BNB`, `XRP`, `LINK`), `4h` closed bars, `48h` rebalance cadence (`rebalanceBars = 12`). |
| **Trend qualification** | `close > EMA(120)` (20 days) AND `120`-bar return `> 0`. |
| **Crash shield** | `minBreadth = 0.50` (`< 3/6` assets trending -> flatten all holdings to `100% USDT` cash). |
| **Selection & weighting** | Top `K = 3` by `mom_i / dailyVol_i`, weighted inversely by `dailyVol_i` (`60`-bar RMS return × `sqrt(6)`). |
| **Portfolio risk caps** | Target daily volatility `3.5%`, `maxGrossExposure = 95%`, `maxSingleAssetWeight = 40%`, `minOrderNotional = 25 USDT`. |
| **Turnover control** | `deadbandWeight = 5%` of equity (suppresses minor weight drift; full exits to `0` always execute). |
| **Drawdown throttle** | Engages `0.50x` gross exposure at `8.0%` portfolio drawdown; releases at `4.0%` drawdown (`OnSave`/`OnLoad` restart-safe). |
| **Execution & fees** | Binance Spot VIP0 (`makerFee = 0.001`, `takerFee = 0.001` = 10 bps/side), `barExecution = OhlcPath`, `probSlippage = 0.1`, `fillModelSeed = 42`, `closePositionsAtEnd = true`. |

---

## 3. Verifiable Figures (`result.json`)

The saved [`result.json`](./result.json) was generated directly by `Bytex.Cli` from [`backtest.json`](./backtest.json) over all 35 months (`2024-01-01T04:00:00Z` to `2026-12-01T00:00:00Z`, `38,340` real bars). Rerunning `backtest.json` twice from scratch produces **100% byte-for-byte identical** orders, fills, positions, accounts, and equity curves (`0.847s` wall time).

| Metric | Reported Value (`result.json`) | Units / Notes |
| --- | --- | --- |
| **Iterations (bars)** | `38,340` | `6,390` closed 4h bars × `6` spot markets (`2024-01` – `2026-11`) |
| **Total orders / fills** | `441` orders / `441` fills | `0` rejected orders, `0` faulted strategies |
| **Closed / open positions** | `192` closed / `0` open | `68` winners (`35.4%`), `124` losers; avg hold `6d 21h 45m` |
| **Starting balance** | `100,000.00` | `USDT` (`0` coin inventory) |
| **Ending balance** | `133,965.57119728` | `USDT` (**`+33.97%`** net return after fees vs `+13.24%` EW 6-coin B&H) |
| **Realized P&L (net)** | `+33,965.57119728` | `USDT` (`+$176.90` expectancy per closed position) |
| **Total commissions** | `9,415.71844232` | `USDT` (Binance Spot VIP0 10 bps/side) |
| **Gross P&L (before fees)** | `+43,381.28963960` | `USDT` |
| **Maximum drawdown** | `32,276.94739946` (`21.53%`) | `USDT` / `%` of peak equity (**`-66.6%`** lower than `64.54%` EW B&H) |
| **Sharpe / Sortino / PF** | `+0.477` / `+0.737` / `1.294` | Net of 20 bps round-trip VIP0 fees & slippage |

### Per-Asset Attribution (`result.json` — 5 of 6 Assets Net Profitable)

| Market | Closed Positions | Win Rate | Fills | Net Realized P&L (`USDT`) | Commissions (`USDT`) |
| --- | ---: | ---: | ---: | ---: | ---: |
| `ETHUSDT` | 26 | 38.5% | 63 | `+15,007.79` | `1,340.66` |
| `BNBUSDT` | 39 | 33.3% | 90 | `+7,851.44` | `2,293.56` |
| `BTCUSDT` | 37 | 35.1% | 89 | `+6,254.53` | `2,292.48` |
| `LINKUSDT` | 32 | 46.9% | 73 | `+6,198.22` | `1,188.79` |
| `XRPUSDT` | 20 | 35.0% | 46 | `+6,113.56` | `834.29` |
| `SOLUSDT` | 38 | 26.3% | 80 | `-7,459.97` | `1,465.93` |
| **Total** | **192** | **35.4%** | **441** | **`+33,965.57`** | **`9,415.72`** |

---

## 4. Validation, Out-of-Sample Holdout, Ablation & Sensitivity

### 4.1 Strict Chronological Split vs Equal-Weight 6-Coin Buy & Hold Benchmark

All parameters (`trendPeriod = 120`, `volatilityPeriod = 60`, `topK = 3`, `minBreadth = 0.50`, `targetDailyVol = 0.035`, `rebalanceBars = 12`, `deadbandWeight = 0.05`, `drawdownThrottlePct = 8.0`) were locked solely on **In-Sample (`2024-01-01` – `2025-06-30`)** before evaluating **Out-of-Sample Holdout (`2025-07-01` – `2026-11-30`)** once untouched.

| Window (UTC) | Strategy Net Return | Strategy Max DD | Strategy Sharpe / PF | EW 6-Coin B&H Return | EW 6-Coin B&H Max DD |
| --- | ---: | ---: | ---: | ---: | ---: |
| **In-Sample (`2024-01` – `2025-06`)** | **`+34.80%`** (`+$34,800.10`) | `21.53%` | `+0.781` / `1.504` | `+100.19%` | `46.77%` |
| **OOS Holdout standalone (`2025-07` – `2026-11`)** | **`-20.68%`** (`-$20,675.60`) | **`26.18%`** | `-0.870` / `0.478` | `-39.17%` | `64.67%` |
| **Full 35m continuous (`result.json`)** | **`+33.97%`** (`+$33,965.57`) | **`21.53%`** | **`+0.477` / `1.294`** | `+13.24%` | `64.54%` |

**Honest takeaway:**
- During the severe 17-month OOS crypto bear drawdown (`2025-07` – `2026-11`, where equal-weight 6-coin Buy & Hold fell **`-39.17%`** with a **`64.67%`** peak-to-trough crash), the standalone untouched OOS strategy cut the loss nearly in half (`-20.68%`) and slashed peak drawdown by **59.5%** (`64.67% → 26.18%`).
- Note why continuous 35-month net P&L (`+$33,965.57`) is almost identical to standalone In-Sample (`+$34,800.10`, only `-$834.53` net giveback across the entire 17-month bear market): in the continuous run, the stateful `DrawdownThrottle` carried its mid-2025 equity high-water mark into the late-2025/2026 distribution phase and stayed throttled at `0.50x` exposure, whereas standalone OOS resets its high-water mark to a fresh `100,000 USDT` on `2025-07-01`. Over the full 35-month bull+bear cycle, the strategy delivers **`2.56x`** the net return of equal-weight Buy & Hold (`+33.97%` vs `+13.24%`) with **one-third the maximum drawdown (`21.53%` vs `64.54%`)**.

### 4.2 Structural Component Ablation (Full 35m: `2024-01` – `2026-11`)

| Configuration | Fills | Net P&L (`USDT`) | Return | Max DD | Commissions (`USDT`) | Sharpe | Profit Factor |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **No Breadth Crash Shield** (`minBreadth = 0`) | 540 | `+29,190.86` | `+29.19%` | `29.68%` | `12,776.43` | `+0.395` | `1.185` |
| **No Drawdown Throttle** (`throttle = 99%`) | 493 | `+45,579.13` | `+45.58%` | `32.23%` | `17,180.36` | `+0.482` | `1.221` |
| **No Rebalance Deadband** (`deadband = 0`) | 848 | `+26,471.62` | `+26.47%` | `21.95%` | `9,529.30` | `+0.420` | `1.249` |
| **No Volatility Scaling** (`targetVol = 1.0`) | 446 | `+38,724.83` | `+38.72%` | `23.62%` | `9,816.98` | `+0.520` | `1.331` |
| **Full Strategy (`result.json`)** | **441** | **`+33,965.57`** | **`+33.97%`** | **`21.53%`** | **`9,415.72`** | **`+0.477`** | **`1.294`** |

- **Breadth Crash Shield:** Cuts full-period MaxDD by **27.5%** (`29.68% → 21.53%`), cuts standalone OOS MaxDD by **33.0%** (`39.06% → 26.18%`), cuts commissions by **26.3%**, and adds `+$4,774.71` net profit.
- **Rebalance Deadband (`5%`):** Cuts order fills by **48.0%** (`848 → 441` fills) and adds **`+$7,493.95`** net profit by eliminating noise churn.
- **Drawdown Throttle (`8% → 0.50x`):** Cuts MaxDD by **33.2%** (`32.23% → 21.53%`), cuts commission burn by **45.2%** (`$17,180 → $9,416`), and raises Profit Factor (`1.221 → 1.294`).

### 4.3 Cost Decomposition & Intrabar Path Sensitivity (Full 35m)

| Scenario | Bar Execution Mode | Fee / Side | `probSlippage` | Fills | Net P&L (`USDT`) | Return | Max DD | Commissions (`USDT`) | Sharpe | PF |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Zero friction | `OhlcPath` | `0 bps` | `0.0` | 441 | `+39,656.41` | `+39.66%` | `21.22%` | `0.00` | `+0.532` | `1.347` |
| Institutional VIP | `OhlcPath` | `4 bps` | `0.1` | 441 | `+43,347.78` | `+43.35%` | `20.87%` | `3,938.81` | `+0.564` | `1.372` |
| **Canonical (VIP0)** | **`OhlcPath`** | **`10 bps`** | **`0.1`** | **441** | **`+33,965.57`** | **`+33.97%`** | **`21.53%`** | **`9,415.72`** | **`+0.477`** | **`1.294`** |
| 2x fee stress | `OhlcPath` | `20 bps` | `0.1` | 453 | `+25,430.31` | `+25.43%` | `22.62%` | `18,059.74` | `+0.396` | `1.226` |
| Intrabar high-first | `HighFirst` | `10 bps` | `0.1` | 441 | `+33,965.57` | `+33.97%` | `21.53%` | `9,415.72` | `+0.477` | `1.294` |
| Intrabar low-first | `LowFirst` | `10 bps` | `0.1` | 441 | `+33,965.57` | `+33.97%` | `21.53%` | `9,415.72` | `+0.477` | `1.294` |

- **Robust under 2x retail fees:** Remains **`+25.43%` net profitable** (`Sharpe +0.396`, `PF 1.226`) even at `20 bps/side` (`40 bps` round-trip). *(At `4 bps` with `probSlippage = 0.1`, one-tick slippage shifts a borderline drawdown-throttle crossing by one bar compared to `probSlippage = 0.0`, producing `+43.35%` vs `+39.66%` — normal discrete threshold sensitivity rather than slippage creating edge.)*
- **Zero intrabar ordering dependence:** Because all entries/exits are bar-close market orders (no intrabar bracket race), `OhlcPath`, `HighFirst`, and `LowFirst` produce **identical** fills, balance (`133,965.57119728 USDT`), and drawdown (`21.53%`).

---

## 5. Reproduce the Run

Run all commands from the **repository root** (`BYTEX-TRADE/bytex` commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, `.NET 10 SDK`).

### Step 1: Fetch all 6 public Binance Vision 4h spot archives & verify SHA-256 checksums

The included zero-dependency script downloads 35 monthly archives (`2024-01` through `2026-11`) for all 6 symbols, converts open timestamps to BYTEX bar-close `unix_ms`, verifies exact counts (`6,390` × 6 = `38,340` bars) and per-file SHA-256 checksums, and writes the 6 instrument JSONs outside `examples/`:

```sh
python3 examples/community/SaiyidinaFadhailAmal-breadth-vol-parity/scripts/prepare_data.py --out-dir ./data-bvp
# On Windows PowerShell, use `python` instead of `python3`:
# python examples/community/SaiyidinaFadhailAmal-breadth-vol-parity/scripts/prepare_data.py --out-dir ./data-bvp
```

Verified CSV SHA-256 checksums (LF line endings, `6,390` rows each):
- `btcusdt_4h_binance_spot.csv`: `c01cac5f00ea4cbea3ed938f87df623de5552950c7877e397e3b920228dec35b`
- `ethusdt_4h_binance_spot.csv`: `0f5f9d1f04eb52862c059bcf6cba6dd4b5622ae3e8f5b995aefcc1a526502b16`
- `solusdt_4h_binance_spot.csv`: `50c8688a66fc5311f878f648c310991f163a9f11ea7ba988b3d33c6344d62103`
- `bnbusdt_4h_binance_spot.csv`: `81f8d7a8bef5a02e8938285343818a7f9c0d4257f1fcafcb6c43e8db530c94e6`
- `xrpusdt_4h_binance_spot.csv`: `0f9d1bd2b7b7e17d61c62faef740b638d614e2e307d08469d33fe32a3e494441`
- `linkusdt_4h_binance_spot.csv`: `697c6e9d60f107a0b999eff2ea442acea71ba52aecc888cc5a5f97f43c24c128`

### Step 2: Import all 6 instruments and bar streams into `./catalog`

```sh
for SYM in BTCUSDT ETHUSDT SOLUSDT BNBUSDT XRPUSDT LINKUSDT; do
  LOW=$(echo "$SYM" | tr '[:upper:]' '[:lower:]')
  dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file "./data-bvp/binance-${LOW}.json"
  dotnet run --project src/Bytex.Cli -- catalog import-csv \
    --path ./catalog \
    --file "./data-bvp/${LOW}_4h_binance_spot.csv" \
    --kind bars \
    --instrument "bx-market:v2/BINANCE/${SYM}" \
    --candle-series "bx-candle:v2/BINANCE/${SYM}/hour/4/last/provider" \
    --timestamp-format unix_ms
done
```

### Step 3: Build the C# strategy plugin & run its xUnit test suite

`BreadthVolParity.Strategy.csproj` marks engine references `<Private>false</Private><ExcludeAssets>runtime</ExcludeAssets>`, so `bin/Release/net10.0/` emits only `BreadthVolParity.Strategy.dll`:

```sh
dotnet build examples/community/SaiyidinaFadhailAmal-breadth-vol-parity/strategy/BreadthVolParity.Strategy.csproj -c Release

dotnet test examples/community/SaiyidinaFadhailAmal-breadth-vol-parity/strategy.tests/BreadthVolParity.Strategy.Tests.csproj
```

The `7/7` public-API `BacktestEngine` unit tests (verified in both Debug and Release) cover: multi-asset timestamp synchronization and forming-revision filtering, inverse-volatility capital allocation, market-breadth crash shield flattening to USDT cash, rebalance deadband turnover reduction, drawdown throttle latching and two-phase `OnSave()`/`OnLoad()` full-engine restart persistence, deterministic replay under hostile `CommaDecimalCulture`, and configuration validation.

### Step 4: Run the backtest & verify exact reproducibility

```sh
dotnet run --project src/Bytex.Cli -- \
  --plugins examples/community/SaiyidinaFadhailAmal-breadth-vol-parity/strategy/bin/Release/net10.0 \
  backtest \
  --config examples/community/SaiyidinaFadhailAmal-breadth-vol-parity/backtest.json \
  --output ./reports
```

Compare `./reports/saiyidinafadhailamal-breadth-vol-parity/result.json` against the submitted [`result.json`](./result.json) — every order, fill, position, account balance, and equity point matches identically across repeated runs.

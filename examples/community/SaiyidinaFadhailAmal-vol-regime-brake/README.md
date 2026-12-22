# Adaptive Volatility-Compression Breakout with Stateful Drawdown Brake

- **Author:** `@SaiyidinaFadhailAmal`
- **Format:** Engine v2 JSON Strategy Document (`strategy.json`) + companion C# `INodeTypeProvider` / `IStatefulNode` plugin (`VolRegimeBrake.Nodes`)
- **Engine baseline:** `BYTEX-TRADE/bytex` commit `9a6856b11a0cf7aad80eb03e0866953200437563` (Engine `1.0.1`, `.NET 10`)
- **Market & timeframe:** `BINANCE` Spot `BTCUSDT` (`bx-market:v2/BINANCE/BTCUSDT`), `1h` completed bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider`)
- **Account model:** Spot Cash account, `100,000 USDT` starting balance (`0 BTC`, so 100% of reported P&L and drawdown comes strictly from strategy trades with zero passive inventory drift)

---

## 1. Trading Idea

Directional crypto breakouts have a well-documented regime asymmetry: breakouts emerging out of **volatility compression** tend to produce cleaner expansion follow-through with tighter initial stop distances, whereas breakouts occurring after volatility has already expanded suffer high whipsaw rates and fee drag. Furthermore, when a market transitions from trend expansion into prolonged range chop, naive always-on breakout systems suffer clustered consecutive stop-outs.

This strategy encodes that thesis directly in BYTEX's v2 Strategy Document architecture, pairing built-in trend, breakout, and exit nodes with two custom fixed-point `decimal` plugin nodes (`vrb.*`):

1. **`vrb.compression` (`VolatilityCompressionNode`):** Computes the rolling short-horizon (`24`h) average True Range as a percentage of close divided by the rolling long-horizon (`168`h = 1 week) baseline:

   ```text
   ratio_t = mean(TR / Close, last 24 bars) / mean(TR / Close, last 168 bars)
   ```

   Entries are permitted only when `ratio_t <= 0.90` (short-term volatility compressed at least 10% below its weekly baseline).
2. **`vrb.drawdownBrake` (`DrawdownBrakeNode` — `IPositionEventObserver`, `IStatefulNode`):** Tracks cumulative realized P&L, peak equity, episode peak equity, and consecutive losing closed positions. When either **3 consecutive losses** occur or **episode realized drawdown reaches 4.0%**, the node trips a **72-bar (3-day) entry cooldown** and re-anchors the episode peak. If cumulative realized drawdown reaches **15.0%**, a hard stop halts new entries. State is persisted via `SaveState()` / `LoadState(JsonElement)` using `CultureInfo.InvariantCulture` and keyed by bar `EventTime` (rather than process-local `Frame.Index`), so a process crash or warm-up replay mid-cooldown never drops remaining cooldown bars or re-fires early.

---

## 2. Entry, Exit & Risk Rules

| Component | Rule / Configuration |
| --- | --- |
| **Direction & concurrency** | Long-only spot, `onlyWhenFlat: true` (max 1 open position at a time). |
| **Macro trend filter** | `bars:close > EMA(200)` AND `24`-bar percentage slope of `EMA(200) > 0`. |
| **Volatility regime gate** | `vrb.compression`: `shortPeriod = 24`, `lookback = 168`, `maxRatio = 0.90`. |
| **Entry trigger** | `bars:close > Donchian(48, excludeCurrent = true).upper`. |
| **Portfolio circuit-breaker** | `vrb.drawdownBrake`: `maxConsecutiveLosses = 3`, `episodeDrawdownPct = 4.0%`, `cooldownBars = 72`, `hardStopDrawdownPct = 15.0%` (captures starting venue account balance automatically once cached; `referenceCapital = 100000` is fallback only). |
| **Position sizing (`act.order`)** | `riskPercent = 1.5%` of free USDT balance using dynamic stop reference `close - 3.0 * ATR(24)`, hard-capped at `maxPercentOfBalance = 50%` of free balance so low-volatility regimes never over-concentrate. |
| **Protective stop (`risk.exit`)** | Stop-market order anchored at entry minus `3.0 * ATR(24)`. |
| **Profit target (`risk.exit`)** | Limit order at `4.0R` (`4.0 *` initial risk distance) above entry. |
| **Trailing stop (`risk.exit`)** | Activates once trade reaches `+1.5R`, trailing `2.5 * ATR(24)` behind bar close (monotonically tightening only). |
| **Time stop (`risk.exit`)** | Flat-out after `168` bars (7 days) to prevent capital lockup in stalled breakouts. |
| **Fees & execution assumptions** | Binance Spot VIP0 instrument rates (`makerFee = 0.001`, `takerFee = 0.001` = 10 bps/side), `barExecution = OhlcPath`, `probSlippage = 0.1`, `fillModelSeed = 42`, `closePositionsAtEnd = true`. |

---

## 3. Verifiable Figures (`result.json`)

The saved [`result.json`](./result.json) was generated directly by `Bytex.Cli` from [`backtest.json`](./backtest.json) over the full 35-month real Binance Spot `BTCUSDT` 1h dataset (`2024-01-01T01:00:00Z` to `2026-12-01T00:00:00Z`, `25,560` bars). Rerunning `backtest.json` twice from scratch produces identical figures across every order, fill, position, account snapshot, and equity curve point.

| Metric | Reported Value (`result.json`) | Units / Notes |
| --- | --- | --- |
| **Iterations (bars)** | `25,560` | 1-hour closed bars (`2024-01` – `2026-11`) |
| **Total orders / fills** | `197` orders / `130` fills | `0` faulted strategies |
| **Closed / open positions** | `65` closed / `0` open | `22` winners (`33.85%`), `43` losers |
| **Starting balance** | `100,000.00` | `USDT` |
| **Ending balance** | `97,913.91945155` | `USDT` (`-2.09%` net return after fees) |
| **Realized P&L (net)** | `-2,086.08054845` | `USDT` |
| **Total commissions** | `6,619.73822855` | `USDT` (Binance Spot VIP0 10 bps/side) |
| **Gross P&L (before fees)** | `+4,533.65768010` | `USDT` (`+13.7 bps/trade` gross edge) |
| **Maximum drawdown** | `8,603.53819172` (`8.08%`) | `USDT` / `%` of peak equity |
| **Profit factor / Sharpe** | `0.945` / `-0.066` | Net of 20 bps round-trip fees |
| **Drawdown brake trips** | `7` cooldown trips, `0` hard stops | Verified via `--document-diagnostics` (`decisions.jsonl`); all 7 fired on `3 consecutive losses` (trip #1 simultaneously reached `4.13%` episode DD). |

---

## 4. Validation, Out-of-Sample Holdout, Ablation & Sensitivity

### 4.1 Strict Chronological Split (In-Sample vs Untouched Holdout)

Parameters (`maxVolRatio = 0.90`, `stopAtrMult = 3.0`, `targetR = 4.0`, `trailAtrMult = 2.5`) were frozen solely on the **In-Sample** window (`2024-01-01` – `2025-06-30`) before touching the **Out-of-Sample Holdout** (`2025-07-01` – `2026-11-30`). Holdout results are reported untouched without re-fitting.

| Window | Period (UTC) | Closed Trades | Win Rate | Net P&L (`USDT`) | Return | Max DD | Commissions (`USDT`) | Gross / Fee / Net (`bps/trade`) | Profit Factor | Sharpe |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | ---: | ---: |
| **In-Sample** | `2024-01-01` – `2025-06-30` | 38 | 42.1% | `+5,650.56` | `+5.65%` | `6.95%` | `3,850.91` | `+49.5` / `20.1` / `+29.4` | `1.249` | `+0.412` |
| **OOS Holdout (untouched)** | `2025-07-01` – `2026-11-30` | 27 | 25.9% | `-7,655.64` | `-7.66%` | `9.35%` | `2,641.53` | `-37.9` / `20.0` / `-57.9` | `0.458` | `-1.114` |
| **Full 35m (`result.json`)** | `2024-01-01` – `2026-11-30` | 65 | 33.8% | `-2,086.08` | `-2.09%` | `8.08%` | `6,619.74` | `+13.7` / `20.0` / `-6.3` | `0.945` | `-0.066` |

**Honest takeaway:** Trend breakouts earn a clear net positive return (`+5.65%`, `+29.4 bps/trade` net) during directional bull expansion (`2024-01` – `2025-06`), and lose money (`-7.66%`) during late-cycle range distribution/chop (`2025-07` – `2026-11`). Across the full 35-month cycle, the signal retains positive **gross** expectancy (`+4,533.66 USDT`, `+13.7 bps/trade`), which sits just below retail Binance VIP0 round-trip taker cost (`20.0 bps/trade`).

> **Note on IS + OOS vs Full 35m arithmetic:** Each split in Table 4.1 was executed as an independent BYTEX backtest starting from `100,000 USDT` with `closePositionsAtEnd = true` and `fillModelSeed = 42` (using `start` / `end` nanosecond bounds on the same `./catalog`). Standalone IS + OOS (`+5,650.56 - 7,655.64 = -2,005.08 USDT`) differs slightly from the continuous 35-month run (`-2,086.08 USDT`) because Position #38 opened on `2025-06-25T01:00Z` and closed on `2025-07-02T01:00Z` (`-627.15 USDT` time-stop in the continuous run, whereas standalone IS force-closed it profitably at the `2025-06-30` boundary), and standalone OOS restarts from fresh `100,000 USDT` capital, warm-up, and fill-model RNG state.

### 4.2 Structural Component Ablation (Value of Custom Plugin Nodes)

To prove both custom plugin nodes pull real weight rather than adding complexity, each node was structurally removed from the document graph and re-tested on identical data and execution settings:

| Configuration (Full 35m: `2024-01` – `2026-11`) | Closed Trades | Net P&L (`USDT`) | Max DD | Commissions (`USDT`) | Gross / Net (`bps/trade`) | OOS Holdout Max DD |
| --- | ---: | ---: | ---: | ---: | --- | ---: |
| **Raw Breakout** (no `vrb.compression`, no `vrb.drawdownBrake`) | 151 | `-9,504.77` (`-9.50%`) | `22.11%` | `14,721.61` | `+7.1` / `-12.9` | `16.92%` |
| **Brake only** (no `vrb.compression`) | 106 | `-8,137.05` (`-8.14%`) | `16.64%` | `10,645.73` | `+4.7` / `-15.3` | `15.89%` |
| **Compression only** (no `vrb.drawdownBrake`) | 67 | `-2,764.65` (`-2.76%`) | `9.17%` | `6,836.26` | `+11.9` / `-8.1` | `9.08%` |
| **Full Strategy (`vrb.compression` + `vrb.drawdownBrake`)** | **65** | **`-2,086.08` (`-2.09%`)** | **`8.08%`** | **`6,619.74`** | **`+13.7` / `-6.3`** | **`9.35%`** |

Compared to the raw Donchian + EMA(200) breakout baseline, adding `vrb.compression` and `vrb.drawdownBrake`:
- Cuts full-period maximum drawdown by **63.5%** (`22.11%` → `8.08%`) and OOS holdout drawdown by **44.7%** (`16.92%` → `9.35%`).
- Cuts commission burn by **55.0%** (`14,721.61` → `6,619.74 USDT`) by filtering 86 expanded-volatility whipsaw entries.
- Nearly **doubles gross edge per trade** (`+7.1` → `+13.7 bps/trade`) and reduces net loss by **78.1%** (`-9,504.77` → `-2,086.08 USDT`).
- **Component nuance:** `vrb.compression` carries the majority of the drawdown and churn reduction across both IS and OOS. Over the full 35-month cycle `vrb.drawdownBrake` further improves net P&L by `+678.57 USDT` and lowers peak drawdown (`9.17%` → `8.08%`), while on the shorter 27-trade OOS holdout alone its 72-hour cooldown sat out one rebounding breakout after a 3-loss streak (`9.08%` → `9.35%` OOS DD) — reported verbatim without re-tuning cooldown length on holdout.

### 4.3 Cost Decomposition & Intrabar Path Sensitivity (Full 35m)

| Scenario | Bar Execution Mode | Fee / Side | `probSlippage` | Closed Trades | Net P&L (`USDT`) | Max DD | Commissions (`USDT`) | Net (`bps/trade`) |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Zero friction | `OhlcPath` | `0 bps` | `0.0` | 66 | `+2,838.04` (`+2.84%`) | `7.41%` | `0.00` | `+8.2` |
| Slippage only | `OhlcPath` | `0 bps` | `0.1` | 65 | `+4,479.21` (`+4.48%`) | `5.93%` | `0.00` | `+13.1` |
| **Canonical (VIP0)** | **`OhlcPath`** | **`10 bps`** | **`0.1`** | **65** | **`-2,086.08` (`-2.09%`)** | **`8.08%`** | **`6,619.74`** | **`-6.3`** |
| 2x fee stress | `OhlcPath` | `20 bps` | `0.1` | 65 | `-8,244.84` (`-8.24%`) | `12.09%` | `12,824.11` | `-25.7` |
| Intrabar high-first | `HighFirst` | `10 bps` | `0.1` | 65 | `-2,086.08` (`-2.09%`) | `8.08%` | `6,619.74` | `-6.3` |
| Intrabar low-first | `LowFirst` | `10 bps` | `0.1` | 65 | `-2,086.08` (`-2.09%`) | `8.08%` | `6,619.74` | `-6.3` |

- **Break-even fee hurdle:** `~6.8 bps/side` (`~13.7 bps` round-trip). Institutional VIP / maker execution is required to realize the gross edge live.
- **Discrete path sensitivity (`Zero friction` vs `Slippage only`):** At `0 bps` fee, enabling `probSlippage = 0.1` shifts one borderline fill by 1 tick (`$0.01`), changing a stop/entry cascade from `66` to `65` trades and raising P&L from `+2,838.04` to `+4,479.21 USDT` (`MaxDD 7.41% → 5.93%`). That illustrates normal discrete path noise on `N = 65` trades rather than slippage creating edge; once realistic `10 bps` taker fees are applied, friction dominates (`-6,619.74 USDT`).
- **Zero intrabar ordering dependence:** `OhlcPath`, `HighFirst`, and `LowFirst` produce **identical** fills, ending balance (`97,913.91945155 USDT`), and drawdown (`8.08%`), confirming no single bar triggers both the `3.0*ATR` stop and the `4.0R` target simultaneously.
- **Methodology for auxiliary runs (Tables 4.1–4.3):** All split, ablation, fee-tier, and `BarExecutionMode` comparisons were executed against the same `./catalog` and compiled `VolRegimeBrake.Nodes.dll` via temporary run configurations outside `examples/` (`feeModel: { kind: "percent", rate }`, `barExecution`, and structural graph removal for ablations).

---

## 5. Reproduce the Run

Run all commands from the **repository root** (`BYTEX-TRADE/bytex` commit `9a6856b11a0cf7aad80eb03e0866953200437563`, `.NET 10 SDK`).

### Step 1: Fetch public Binance Vision 1h candles & verify SHA-256

The included zero-dependency script downloads 35 public monthly archives (`BTCUSDT-1h-2024-01.zip` through `BTCUSDT-1h-2026-11.zip`) from `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/`, converts open timestamps (handling the Jan 2025 `ms` → `us` format shift) to BYTEX bar-close `unix_ms`, verifies the exact row count (`25,560`) and SHA-256 checksum (`11084ff0c1cb8db32628f95fc09a47aee185e74fd86ce6b6b7402f6bdf9b8e92`), and writes the instrument JSON outside `examples/`:

```sh
python3 examples/community/SaiyidinaFadhailAmal-vol-regime-brake/scripts/prepare_data.py --out-dir ./data
# On Windows PowerShell, use `python` instead of `python3`:
# python examples/community/SaiyidinaFadhailAmal-vol-regime-brake/scripts/prepare_data.py --out-dir ./data
```

### Step 2: Import instrument and bars into `./catalog`

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file ./data/binance-btcusdt.json

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./data/btcusdt_1h_binance_spot.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
```

### Step 3: Build the custom node plugin & run its unit tests

`VolRegimeBrake.Nodes.csproj` marks engine project references `<Private>false</Private><ExcludeAssets>runtime</ExcludeAssets>`, so its output directory contains only `VolRegimeBrake.Nodes.dll` and loads cleanly alongside either Debug or Release CLI builds:

```sh
dotnet build examples/community/SaiyidinaFadhailAmal-vol-regime-brake/nodes/VolRegimeBrake.Nodes.csproj -c Release

dotnet test examples/community/SaiyidinaFadhailAmal-vol-regime-brake/nodes.tests/VolRegimeBrake.Nodes.Tests.csproj
```

The 100% public-API `BacktestEngine` test suite (`7/7` tests) verifies exact `vrb.compression` decimal arithmetic and flat zero-volatility safety, `vrb.drawdownBrake` consecutive-loss resets, episode-drawdown peak re-anchoring, actual venue capital capture, hard-stop latching, mid-cooldown `SaveState()` / `LoadState()` restart persistence (including warm-up replay and reset `Frame.Index = 0`), `CommaDecimalCulture` invariance on `Emit(...)` and state JSON, and document validation with and without the plugin.

### Step 4: Validate the strategy document

Without `--plugins`, BYTEX refuses the document cleanly with `NODE_PROVIDER_MISSING` (`VolRegimeBrake.Nodes (vrb) 1.0 or later`). With `--plugins` and `--catalog`, it passes with `0 warnings`:

```sh
dotnet run --project src/Bytex.Cli -- \
  --plugins examples/community/SaiyidinaFadhailAmal-vol-regime-brake/nodes/bin/Release/net10.0 \
  documents validate \
  --document examples/community/SaiyidinaFadhailAmal-vol-regime-brake/strategy.json \
  --catalog ./catalog
```

### Step 5: Run the backtest & verify reproducibility

```sh
dotnet run --project src/Bytex.Cli -- \
  --plugins examples/community/SaiyidinaFadhailAmal-vol-regime-brake/nodes/bin/Release/net10.0 \
  backtest \
  --config examples/community/SaiyidinaFadhailAmal-vol-regime-brake/backtest.json \
  --output ./reports
```

Compare `./reports/saiyidinafadhailamal-vol-regime-brake/result.json` against the submitted [`result.json`](./result.json) (all trading, balance, order, fill, position, and equity curve fields match identically across repeated runs).

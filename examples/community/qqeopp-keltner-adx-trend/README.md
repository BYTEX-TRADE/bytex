# Keltner ADX Trend Expansion (`qqeopp-keltner-adx-trend`)

An original version 2 BYTEX strategy document that enters long breakouts above an ATR-scaled Keltner Channel only when Wilder ADX confirms directional trend strength, RSI is below exhaustion, daily realized loss is within budget, and no post-loss cooldown is active.

## Trading Idea & Architecture

Unfiltered moving-average crossover strategies suffer heavy whipsaw and commission drag in choppy regimes. This strategy separates **entry gating** and **position management** across two explicit strategy phases (`entry` and `manage`) and combines volatility-channel breakout detection with directional regime filtering and layered risk controls:

- **Market & Input**: `bx-market:v2/SIM/BTCUSDT` (spot, 1-minute provider candles `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Indicators**:
  - `ind.keltner` (`kcPeriod = 20`, `kcMult = 1.5`, `kcAtr = 10`) — dynamic volatility channel around the 20-bar EMA (`kc:upper`, `kc:middle`, `kc:lower`).
  - `ind.adx` (`adxPeriod = 14`) — Wilder ADX (`adx:value`) and directional lines (`adx:plusDi`, `adx:minusDi`) to distinguish directional expansion from sideways chop.
  - `ind.rsi` (`period = 14`) — momentum ceiling to avoid chasing overextended breakouts.
  - `ind.atr` (`period = 14`) — volatility-scaled buffer for the protective stop.
- **Entry Conditions** (all evaluated on confirmed bar close in the `entry` phase; transitions to `manage` on `buy:filled`):
  1. `bars:close` crosses above `kc:upper` (`cond.cross`, `direction = above`, `confirm = barClose`).
  2. `adx:value > 20` (`adxMin`) — minimum trend strength filter.
  3. `adx:plusDi > adx:minusDi` — bullish directional dominance.
  4. `rsi:value < 75` (`rsiCap`) — rejects exhausted spike entries.
  5. `risk.cooldown` (`cooldownBars = 15`, `afterAnyClose = false`) — blocks re-entry for 15 bars after a losing trade.
  6. `risk.dailyLoss` (`limit = 2`, `unit = percentOfBalance`) — halts new entries if UTC daily realized loss reaches 2% of free quote balance.
- **Position Sizing** (`act.order`, long market entry, `onlyWhenFlat = true`):
  - `riskPercent` sizing targeting `0.5%` (`riskPct`) of account balance risked from entry to the `kc:middle` stop anchor, capped by `maxPercentOfBalance = 5%` (`maxBalancePct`, ~50,000 USDT max notional) so narrow channels never oversize available bar liquidity.
- **Exit & Risk Rules** (`risk.exit`, active in `manage` phase; transitions back to `entry` on `protect:closed` with `repeat.enabled = true`):
  - **Protective stop**: anchored at `kc:middle` minus `1.0 × ATR(14)` (`stopAtrMult`).
  - **Profit target**: `2.5R` multiple of initial entry-to-stop risk (`targetR`).
  - **Breakeven trail**: trails stop to breakeven (`0%` lock-in above entry) once unrealized profit reaches `1.0R`.
  - **Time stop**: closes the position at market after `120` bars (2 hours on 1-minute bars) if neither stop nor profit target has filled.

### Strategy Parameters (`strategy.json`)

| Parameter | Type | Default | Range (Step) | Role |
| --- | --- | ---: | --- | --- |
| `kcPeriod` | `int` | `20` | `5–100` (`1`) | Keltner Channel EMA midline period |
| `kcMult` | `decimal` | `1.5` | `0.5–4` (`0.25`) | Keltner Channel ATR band multiplier |
| `kcAtr` | `int` | `10` | `5–50` (`1`) | Keltner Channel internal ATR period |
| `adxPeriod` | `int` | `14` | `5–50` (`1`) | Wilder ADX and ±DI lookback |
| `adxMin` | `decimal` | `20` | `10–45` (`1`) | Minimum ADX threshold for entry |
| `rsiCap` | `decimal` | `75` | `55–90` (`1`) | Maximum RSI allowed on entry |
| `cooldownBars` | `int` | `15` | `1–120` (`1`) | Post-loss entry cooldown (bars) |
| `stopAtrMult` | `decimal` | `1.0` | `0.25–4` (`0.25`) | ATR buffer below `kc:middle` for initial stop |
| `targetR` | `decimal` | `2.5` | `1–6` (`0.25`) | Risk-reward multiple for profit target |
| `riskPct` | `decimal` | `0.5` | `0.1–3` (`0.1`) | Per-trade risk target (% of balance) |
| `maxBalancePct` | `decimal` | `5` | `1–50` (`1`) | Maximum notional cap (% of free balance) |

## Engine Version, Dataset & Reproducibility

- **Engine Release / Commit**: **BYTEX Engine `1.0.1`** (release tag `v1.0.1` / commit `0cc833d`, `.NET 10.0.405`).
- **Dataset Generator**: Built-in deterministic sample catalog generator (`examples/Bytex.Examples`, `TestData.RandomWalkBars`), producing `bx-market:v2/SIM/BTCUSDT` and `5,000` synthetic 1-minute bars (`seed = 7`, `startPrice = 50000`, `2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z`). No external download or subscription is required.
- **Venue & Fill Assumptions (`backtest.json`)**: `SIM` spot `cash` account, starting balances `1,000,000 USDT` and `10 BTC`, default `0.1%` (10 bps) maker/taker fees, Engine `1.0.1` adverse candle-close market fills, and `10%` bar-volume participation (`bookDepth`, `partialFills`).
- **Parameter Overrides**: None (uses default parameter values defined in `strategy.json`).

### Exact Commands to Validate and Reproduce

Run from the repository root:

```sh
# 1. Generate the deterministic 5,000-bar sample catalog (seed = 7, startPrice = 50000)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate strategy.json standalone (CI mode) and against the generated catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/qqeopp-keltner-adx-trend/strategy.json

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/qqeopp-keltner-adx-trend/strategy.json \
  --catalog ./catalog

# 3. Run the deterministic backtest configuration
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/qqeopp-keltner-adx-trend/backtest.json \
  --output ./reports
```

The Engine writes `reports/qqeopp-keltner-adx-trend/result.json` and `reports/qqeopp-keltner-adx-trend/summary.txt`. Re-running reproduces identical orders, fills, positions, equity curves, and financial metrics byte-for-byte (only wall-clock `runStarted`, `runFinished`, and `elapsedSeconds` differ).

## Reviewer Verification Figures (`result.json`, Engine `1.0.1`)

All monetary metrics are quoted in **`USDT`** (quote currency) and asset quantities in **`BTC`** (base currency).

| Metric | Value | Currency / Units |
| --- | ---: | --- |
| Backtest window | `2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z` | `5,000` 1-minute bars |
| Faulted strategies | `0` | count |
| Total orders | `92` | orders (entries + stop/target/time-stop exits) |
| Total fills | `130` | fills (`74` volume-bounded partial fills, `31.042985 BTC` bounded qty) |
| Positions | `28` (`28` closed, `0` open at end) | long-only spot positions |
| Exit breakdown | `6` target · `14` stop · `8` time-stop (`market`) | closed positions |
| Win rate (closed) | `39.3%` (`39.29%`) | `11` winners, `17` losers (`0` breakeven) |
| Average trade duration | `01:19:10.71` (`4,750.71 s`) | `HH:MM:SS` |
| Starting balances | `1,000,000.00 USDT` · `10.000000 BTC` | `USDT` / `BTC` |
| Ending balances | `999,465.38 USDT` (`999,465.37556550`) · `10.000000 BTC` | `USDT` / `BTC` |
| Gross price PnL (pre-fee) | `+2,268.37 USDT` (`+2,268.37402874`) | `USDT` (`realizedPnl + totalCommissions`) |
| Total commissions | `2,803.00 USDT` (`2,802.99846324`) | `USDT` (`10 bps` taker per side) |
| Net realized / total PnL | `-534.62 USDT` (`-534.62443450`, `-0.05%`) | `USDT` (`%` of starting `USDT`), `0.00 USDT` unrealized |
| Maximum drawdown | `1,708.68 USDT` (`1,708.68134659`, `0.17%`) | `USDT` (`%` of peak equity) |
| Average winner / loser | `+298.28 USDT` / `-224.45 USDT` | `USDT` net of fees (`1.33×` payoff ratio) |
| Largest winner / loser | `+455.96 USDT` / `-309.27 USDT` | `USDT` net of fees |
| Sharpe / Sortino | `-1.72` / `-3.15` | `-1.7157` / `-3.1486` |
| Profit factor | `0.86` | `0.8599` |
| Expectancy | `-19.09 USDT` | `USDT` per closed trade (`-19.0937 USDT`) |

## Risk, Regime & Benchmark Analysis

### Comparison vs. Built-In Baseline (`backtest-ema-cross`) on Engine `1.0.1`

Both strategies were evaluated on the exact same `5,000`-bar synthetic `BTCUSDT` 1-minute dataset (`seed = 7`, `10 bps` fees, Engine `1.0.1` commit `0cc833d`):

| Strategy | Closed Positions | Win Rate | Commissions (`USDT`) | Net PnL (`USDT`) | Max Drawdown (`USDT` / `%`) | Profit Factor |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Built-in `EmaCross` (`backtest-ema-cross`) | `86` | `22.1%` | `4,544.11` | `-2,966.38` (`-0.30%`) | `3,103.48` (`0.31%`) | `0.48` |
| **`qqeopp-keltner-adx-trend`** | **`28`** | **`39.3%`** | **`2,803.00`** | **`-534.62` (`-0.05%`)** | **`1,708.68` (`0.17%`)** | **`0.86`** |

- **Regime filtering effectiveness**: Requiring `ADX > 20`, `+DI > -DI`, `RSI < 75`, and a 15-bar post-loss cooldown cuts trade count by **67%** (`86 → 28`), cuts commission drag by **38%**, trims maximum drawdown by **45%**, and reduces net loss by **82%** relative to the unfiltered crossover baseline.
- **Fee sensitivity on 1-minute bars**: Across the 28 closed trades, the strategy captures **`+2,268.37 USDT` gross pre-fee price edge** (`+81.01 USDT` average gross gain per trade) on an unbiased synthetic random walk, with average winning trades (`+298.28 USDT`) outsizing average losers (`-224.45 USDT`) at a `1.33×` net payoff ratio. Under `10 bps` per-side taker fees (`20 bps` round-trip) plus Engine `1.0.1`'s half-range adverse market-fill slippage, `2,803.00 USDT` of commissions slightly exceeds gross excursion on 1-minute candles. Deploying the identical strategy graph on wider timeframes (`15m`/`1h`) or lower maker-fee tiers lowers fee drag relative to ATR excursion without curve-fitting.
- **Engine `0.11.0` → `1.0.1` update note**: The initial submission (`0.11.0`, commit `a0e400c`) produced `98` orders, `26` positions (`1` open), and `+279.12 USDT` net PnL. In Engine `1.0.1` (`0cc833d`), simulator fixes for adverse candle-close market slippage, triggered stop continuation across partial-fill candles (`#189`), original-price document sizing, and fractional partial-close PnL (`#1478`) changed fill timing so all `28` positions close cleanly (`0` open at end). Both `result.json` and this README are updated to match Engine `1.0.1` (`0cc833d`) identically.

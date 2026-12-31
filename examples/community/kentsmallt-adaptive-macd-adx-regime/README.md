# Adaptive MACD + ADX Regime Momentum (`kentsmallt-adaptive-macd-adx-regime`)

A pure JSON v2 strategy document (`schemaVersion: "2.0"`, 23 nodes, 29 edges, 11 sweepable parameters) that separates **market regime identification** from **momentum entry timing** and wraps every position in multi-layer, volatility-scaled risk management.

---

## Trading Idea

Plain moving-average crossover strategies (like the built-in 1-minute `EmaCross`) suffer severe whipsaw and fee drag during range-bound markets (86 trades and 4,544.11 USDT in taker commissions on the 5,000-bar sample catalog).

This strategy gates entries behind a **four-factor directional regime filter** before accepting a MACD bullish crossover:

1. **Trend Strength (`ind.adx`)**: `ADX(14) >= 22` — stays flat in low-conviction chop.
2. **Directional Dominance (`ind.adx`)**: `+DI > -DI` — requires buyer-dominated directional movement.
3. **Macro Trend Anchor (`ind.ema`)**: `close > EMA(50)` — aligns with the higher-structure uptrend.
4. **Exhaustion Guard (`ind.rsi`)**: `RSI(14) < 70` — avoids chasing overextended spikes.
5. **Momentum Trigger (`ind.macd` + `cond.cross`)**: enters long on a `MACD(12, 26, 9)` bullish crossover above its signal line, only when all regime and risk gates pass.

---

## Architecture Graph

```text
data.bars (1m BTCUSDT)
  ├──► ind.adx(14) ──► [ADX >= 22] & [+DI > -DI] ──┐
  ├──► ind.ema(50) ──► [close > EMA50] ────────────┼──► regimeOk (cond.all) ──┐
  ├──► ind.rsi(14) ──► [RSI < 70] ─────────────────┘                           │
  ├──► ind.macd(12,26,9) ──► [MACD crosses above Signal] ──────────────────────┼──► entryTrigger ──► act.order (Buy 0.5 BTC, flat-only)
  │                                                                            │                           │
  │  risk.cooldown(15) & risk.dailyLoss(2%) & risk.maxPositions(1) ─► riskOk ──┘                           ▼
  │                                                                                                  risk.exit (2.5× ATR SL, 2.5R TP,
  ├──► ind.atr(14) ────────────────────────────────────────────────────────────────────────────────► 1.5× ATR trail after +1.2R, 120-bar time stop)
  └──► [close crosses below EMA50] & data.position(isLong) ──► exitTrigger ──► act.close (macro trend-break exit)
```

---

## Market, Timeframe & Parameters

- **Instrument**: `bx-market:v2/SIM/BTCUSDT` (easily retargetable to any spot/perp venue via the single `instruments[0].marketKey` ref)
- **Candle Series**: 1-minute last-price bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Evaluation**: Bar close (`barClose`, default)

| Parameter | Default | Range | Purpose |
|---|---:|---|---|
| `adxPeriod` | `14` | 5–50 | Wilder ADX lookback |
| `adxThreshold` | `22` | 10–50 | Minimum ADX required to classify market as trending |
| `emaTrendPeriod` | `50` | 20–200 | Macro trend anchor EMA |
| `macdFast` / `macdSlow` / `macdSignal` | `12` / `26` / `9` | 4–30 / 10–60 / 3–25 | Momentum crossover oscillator |
| `rsiPeriod` / `rsiMax` | `14` / `70` | 5–30 / 55–85 | Overbought exhaustion ceiling |
| `atrPeriod` | `14` | 5–50 | Volatility lookback for stops and trailing stops |
| `cooldownBars` | `15` | 0–120 | Mandatory quiet period after any position close |
| `timeStopBars` | `120` | 0–500 | Maximum holding time (2 hours on 1m bars) |

---

## Risk Rules

| Layer | Engine Node | Rule |
|---|---|---|
| Position sizing | `act.order` | Fixed `0.5 BTC` per entry, `onlyWhenFlat: true` |
| Concurrency cap | `risk.maxPositions` | Hard cap of `1` open position on the instrument |
| Post-exit cooldown | `risk.cooldown` | `15` bars after any close (prevents whipsaw re-entry) |
| Daily loss circuit breaker | `risk.dailyLoss` | Halts new entries if daily loss reaches `2%` of account balance |
| Volatility stop & target | `risk.exit` | Initial stop `2.5 × ATR(14)` below entry; take-profit at `2.5R` |
| Profit protection | `risk.exit` | Activates `1.5 × ATR(14)` trailing stop once unrealized gain reaches `+1.2R` |
| Stagnation exit | `risk.exit` | `120`-bar time stop closes stalled trades |
| Structural invalidation | `act.close` | Closes open long immediately if `close` crosses below `EMA(50)` |

---

## Reproduce the Backtest

Verified on BYTEX commit `0cc833d` with `.NET 10.0.405` (Linux x64).

### 1. Generate the deterministic 5,000-bar sample catalog

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

### 2. Validate the strategy document (structure, semantics, and catalog coverage)

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kentsmallt-adaptive-macd-adx-regime/strategy.json \
  --catalog ./catalog
```

Expected output:

```text
Adaptive MACD + ADX Regime Momentum: valid (0 warnings)
```

### 3. Run the backtest

```sh
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/kentsmallt-adaptive-macd-adx-regime/backtest.json \
  --output ./reports
```

The engine writes `./reports/kentsmallt-adaptive-macd-adx-regime/result.json`, matching the submitted `result.json` bit-for-bit across repeated runs (excluding wall-clock run timestamps).

---

## Verified Backtest Results (5,000 1m Synthetic Bars, 2025-01-01 to 2025-01-04)

Starting balances: `1,000,000.00 USDT`, `10.00 BTC` (cash account, simulated book depth & partial fills, default taker commission).

| Metric (USDT) | Adaptive MACD + ADX Regime (This PR) | Baseline `backtest-ema-cross` | Delta |
|---|---:|---:|---:|
| Orders | `60` | `178` | **-66.3%** |
| Fills | `45` | — | — |
| Closed Positions (Open) | `16` (`0` open) | `86` (`0` open) | **-81.4% churn** |
| Avg Trade Duration | `21m 33.75s` | `35m 41.86s` | — |
| Ending Balance (USDT) | `998,576.31620355` | `997,033.61810062` | **+1,542.70 USDT** |
| Realized PnL (USDT) | `-1,423.68379645` (`-0.14%`) | `-2,966.38189938` (`-0.30%`) | **52.0% smaller loss** |
| Total Commissions (USDT) | `858.28132975` | `4,544.11309143` | **-81.1% fee drag** |
| Max Drawdown (USDT) | `1,478.02501578` (`0.15%`) | `3,103.47734354` (`0.31%`) | **-52.4% drawdown** |
| Faulted Strategies | `0` | `0` | Clean |

> **Diagnostic note on the synthetic dataset:** The built-in `write-sample-catalog` 1-minute series is a synthetic geometric random walk with 10 bps taker fees per side (~20 bps round-trip), where any 1-minute taker strategy faces structural fee drag. The regime filter and risk stack cut trade churn and commissions by **81%** and halve maximum drawdown relative to the baseline crossover without curve-fitting parameters to the sample seed. On higher timeframes (15m–4h) with genuine trend autocorrelation and maker execution, the same parameterized graph requires only a `candleSeriesDefinitions` step change.

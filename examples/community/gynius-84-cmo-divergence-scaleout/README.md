# CMO divergence 3-phase scale-out (`gynius-84-cmo-divergence-scaleout`)

Original community strategy entry for Bytex Engine v2 (`schemaVersion: "2.0"`, provider `bytex.document`, no C# plugin). Apache-2.0, same as the repository.

## Trading idea

Three-phase long-only exhaustion reversal (`scan → hold → derisk → scan`) combining Bytex's built-in divergence detector, linear-regression trend quality ($R^2$), risk-percent sizing computed via `ind.math`, and automated partial profit-taking:

1. **`scan` phase (entry):** buys when all hold at bar close:
   - `cond.pattern.divergence` detects **bullish divergence** between `close` and `CMO(14)` over 25 bars;
   - `CMO(14) <= -10` (momentum still depressed);
   - `linreg(30).rSquared <= 0.65` (avoids fighting a clean, persistent downtrend);
   - `risk.dailyLoss` (2% UTC daily limit) and `risk.cooldown` (20 bars after loss) are both `ok`.
2. **`hold` phase (full size):** `risk.exit` protects the trade with a 3× ATR(14) stop, a 3R target, and a 360-bar time stop. `data.position` tracks live `unrealizedR` against `protect:stop`. When `unrealizedR >= 1.2`, the strategy transitions `hold → derisk`.
3. **`derisk` phase (partial exit + runner):** `cond.once` (reset on phase entry) fires `act.scaleOut` once to close **50%** with a reduce-only market sell. `risk.exit` automatically resizes the remaining stop/target to the residual 50% and trails the stop to breakeven (+0.1% lock-in) toward 3R or the 360-bar time stop.

Both `hold` and `derisk` transition back to `scan` on `protect:closed`.

### Originality vs shipped and prior `gynius-84` entries

Distinct from `ema-cross`, `breakout-retest`, `support-bounce`, `#4163` (`atr-compression-breakout`), `#4176` (`bollinger-dip`), and local draft `vwap-stretch-fade`: uses a **3-phase state machine** with `ind.cmo`, `cond.pattern.divergence`, `ind.linreg` ($R^2$ gate), `ind.math` stop-distance derivation, live `data.position:unrealizedR`, and `cond.once` + `act.scaleOut`.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated spot cash account on `SIM`)
- Candle series: `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` (1-minute bars)
- Starting balance: `100,000 USDT` cash, `barExecution: ohlcPath`, venue default maker/taker fees (0.1%).

## Risk rules

- Long-only, no shorting, no leverage, one position at a time (`onlyWhenFlat: true`), no averaging/grid/martingale.
- Position sizing: `riskPercent` **0.5%** of free balance risked over `3 × ATR(14)` (`close - stopAtr * ATR` computed via `ind.math`), hard-capped at **25%** of free balance (`maxPercentOfBalance: 25`).
- Portfolio guards: `risk.dailyLoss` (2% of free balance, UTC day) + `risk.cooldown` (20 bars after any losing close).
- Hard bracket from entry fill + 360-bar time stop + 50% de-risk at +1.2R with breakeven (+0.1%) trail.

## Parameters

| Parameter | Default | Meaning |
| --- | ---: | --- |
| `cmoPeriod` / `cmoMax` | 14 / -10 | Chande Momentum Oscillator period and ceiling |
| `divLookback` | 25 | Bullish divergence lookback (bars) |
| `linregPeriod` / `maxR2` | 30 / 0.65 | Linear regression $R^2$ window and runaway-trend cap |
| `atrPeriod` / `stopAtr` | 14 / 3 | ATR period and initial stop distance (ATR multiples) |
| `targetR` | 3 | Final runner target multiple (R) |
| `scaleOutR` / `scaleOutPct` | 1.2 / 50 | Partial exit trigger (R) and fraction closed (%) |
| `trailAfterR` / `trailLockPct` | 1.2 / 0.1 | Breakeven trail activation (R) and lock-in (%) |
| `timeStopBars` | 360 | Force-close after N bars |
| `riskPct` / `maxBalancePct` | 0.5 / 25 | Risk per trade (%) and notional cap (%) |
| `dailyLossPct` / `cooldownBars` | 2 / 20 | Daily loss limit (%) and post-loss cooldown (bars) |

## Data (synthetic, reproducible)

Generated locally by the repo's deterministic random-walk generator (seed 7, start 50,000 USDT, 10,000 × 1-minute bars, `2025-01-01T00:01Z` → `2025-01-07T22:40Z`). Not real market data; synthetic results do not predict live performance.

- Parquet segment SHA-256: `9DF29D8409E16B6B91A62C9A5AF0ABC309AB93D96F630274193FD94ECBA9F192` (634,133 bytes)
- Instrument JSON SHA-256: `1609235DB73FE2F6091842C8EE0A6834E39D9E16F8C3A51E27835F711CB1FE3A` (488 bytes)
- Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8` (Bytex Engine 1.0.1)

## Reproduce

From the repository root (with .NET 10 SDK):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/gynius-84-cmo-divergence-scaleout/catalog 10000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/gynius-84-cmo-divergence-scaleout/strategy.json --catalog examples/community/gynius-84-cmo-divergence-scaleout/catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/gynius-84-cmo-divergence-scaleout/backtest.json --output ./reports
```

Validation output: `CMO divergence 3-phase scale-out: valid (0 warnings)`.

## Results (`result.json`, currency USDT, quantity BTC)

First-try configuration — **zero parameter tuning or sweeps**.

| Figure | Value |
| --- | ---: |
| Iterations / Events | 10,000 bars / 990 events |
| Orders / Fills | 187 orders / 166 fills |
| Positions | 51 (**51 closed, 0 open** — all long) |
| Mechanics verified | **30 scale-outs**, 17 target (3R), 30 stop (incl. trailed BE), 4 market (time stop) |
| Winners / Losers | 30 / 21 (win rate **58.8%**) |
| Avg winner / loser | +130.93 / −153.45 USDT (largest +217.81 / −171.03) |
| Avg trade duration | 02:08:30.5882352 |
| Commissions | 2,558.1318153 USDT |
| Realized / Unrealized P&L | +705.48809853 / 0.00 USDT |
| **Final account value (USDT)** | **100,705.48809853 USDT (+0.71%)** |
| **Max drawdown** | **1,015.91856242 USDT (1.02%)** |
| Profit factor / Expectancy | **1.22** / +13.83 USDT |
| Sharpe / Sortino | 2.83 / 4.39 |
| Faulted strategies | `[]` |

**Determinism:** running the config twice produced byte-identical SHA-256 hashes for `orders.csv`, `fills.csv`, `positions.csv`, `accounts.csv`, and `equity_USDT.csv` (see `VALIDATION.md`).

**Disclaimer:** synthetic data only; no real venue orders, no API keys, not financial advice.

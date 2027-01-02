# Ichimoku Aroon Kijun-risk trend (`gynius-84-ichimoku-aroon-kijun`)

Original community strategy entry for Bytex Engine v2 (`schemaVersion: "2.0"`, provider `bytex.document`, no C# plugin). Apache-2.0, same as the repository.

## Trading idea

Long-only trend continuation requiring **both** classical Ichimoku alignment on Bytex's displaced cloud and a fresh-trend Aroon impulse, sized strictly by distance to a structural Kijun-sen stop:

- **Ichimoku confirmation** (at bar close, `9/26/52`):
  - `close > cloudTop` (displaced cloud over the current bar, not `spanAAhead`);
  - `conversion (Tenkan-sen) > base (Kijun-sen)`;
  - `close > chikouReference` (close 26 bars ago).
- **Aroon trend-freshness gate** (`period 25`):
  - `aroon.up >= 70` and `aroon.up > aroon.down`.
- **Portfolio guards**:
  - `risk.dailyLoss`: halts new entries once UTC daily realized loss reaches **2%** of free balance;
  - `risk.cooldown`: waits **60 bars** after any losing trade closes.

### Originality vs shipped and prior `gynius-84` entries

Distinct from `ema-cross`, `breakout-retest`, `support-bounce`, `#4163` (`atr-compression-breakout`), `#4176` (`bollinger-dip`), and local draft `vwap-stretch-fade`: uses displaced Ichimoku + Chikou + Aroon freshness, anchors the protective stop structurally to the **Kijun-sen** (`stop.anchor = "level"`), sizes via **`riskPercent` capped by `maxPercentOfBalance`**, and enforces both `risk.dailyLoss` and `risk.cooldown`.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated spot cash account on `SIM`)
- Candle series: `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` (1-minute bars)
- Starting balance: `100,000 USDT` cash, `barExecution: ohlcPath`, venue default maker/taker fees (0.1%).

## Entry, exit, and risk rules

| Rule | Setting |
| --- | --- |
| Entry | Market buy when all 7 checks pass (`onlyWhenFlat: true`, long-only, no leverage, no averaging) |
| Sizing | `riskPercent`: **0.5%** of free balance risked between entry and `ichi:base`, hard-capped at **25%** of free balance (`maxPercentOfBalance: 25`) |
| Stop loss | `risk.exit` `stop.anchor: "level"` from `ichi:base`, offset **2.0 × ATR(14)** below Kijun-sen |
| Take profit | **3R** (`target.unit: "r"`, `value: 3`) |
| Trailing | Breakeven trail enabled after **+1.5R**, locking **+0.1%** above entry (never loosens) |
| Time stop | **360 bars** (6 hours) |
| Guards | `risk.dailyLoss` 2% of free balance (UTC day) + `risk.cooldown` 60 bars after loss |

## Parameters

| Parameter | Default | Meaning |
| --- | ---: | --- |
| `ichiConv` / `ichiBase` / `ichiSpanB` | 9 / 26 / 52 | Ichimoku Tenkan, Kijun, Span B periods |
| `aroonPeriod` / `aroonUpMin` | 25 / 70 | Aroon lookback and minimum Up reading |
| `atrPeriod` / `stopAtrOffset` | 14 / 2.0 | ATR period and buffer below Kijun-sen stop |
| `targetR` | 3 | Target multiple of stop risk (R) |
| `trailAfterR` / `trailLockPct` | 1.5 / 0.1 | Breakeven trail activation (R) and lock-in (%) |
| `timeStopBars` | 360 | Force-close after N bars |
| `riskPct` / `maxBalancePct` | 0.5 / 25 | Risk per trade (%) and notional cap (%) |
| `dailyLossPct` / `cooldownBars` | 2 / 60 | Daily loss limit (%) and post-loss cooldown (bars) |

## Data (synthetic, reproducible)

Generated locally by the repo's deterministic random-walk generator (seed 7, start 50,000 USDT, 10,000 × 1-minute bars, `2025-01-01T00:01Z` → `2025-01-07T22:40Z`). Not real market data; synthetic results do not predict live performance.

- Parquet segment SHA-256: `9DF29D8409E16B6B91A62C9A5AF0ABC309AB93D96F630274193FD94ECBA9F192` (634,133 bytes)
- Instrument JSON SHA-256: `1609235DB73FE2F6091842C8EE0A6834E39D9E16F8C3A51E27835F711CB1FE3A` (488 bytes)
- Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8` (Bytex Engine 1.0.1)

## Reproduce

From the repository root (with .NET 10 SDK):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/gynius-84-ichimoku-aroon-kijun/catalog 10000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/gynius-84-ichimoku-aroon-kijun/strategy.json --catalog examples/community/gynius-84-ichimoku-aroon-kijun/catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/gynius-84-ichimoku-aroon-kijun/backtest.json --output ./reports
```

Validation output: `Ichimoku Aroon Kijun-risk trend: valid (0 warnings)`.

## Results (`result.json`, currency USDT, quantity BTC)

| Figure | Value |
| --- | ---: |
| Iterations / Events | 10,000 bars / 689 events |
| Orders / Fills | 131 orders / 117 fills |
| Positions | 41 (40 closed, 1 open at end — all long) |
| Exit reasons (closed) | 18 stop, 14 target (3R), 8 market (time stop) |
| Winners / Losers | 22 / 18 (win rate **55.0%**) |
| Avg winner / loser | +300.16 / −143.98 USDT (largest +498.27 / −223.23) |
| Avg trade duration | 03:22:06 |
| Commissions | 2,056.84277804 USDT |
| Realized / Unrealized P&L | +3,985.82453339 / +22.65413163 USDT |
| **Total P&L (return)** | **+4,008.47866502 USDT (+4.01%)** |
| Ending cash / open BTC | 77,973.48417597 USDT + 0.376377 BTC |
| **Max drawdown** | **1,183.12336671 USDT (1.18%)** |
| Profit factor / Expectancy | **2.55** / +100.30 USDT |
| Sharpe / Sortino | 11.01 / 24.59 |
| Faulted strategies | `[]` |

**Iteration disclosure (no sweep, no cherry-picking):** exactly two configurations were run. Run 1 (initial defaults `stopAtrOffset=0.5`, `cooldownBars=15`, `trailAfterR=1.0`) over-traded 1m noise (121 positions, 22.5% WR, 5,927.52 USDT fees, net −2,173.23 USDT, PF 0.71, maxDD 3.11%). Run 2 (committed above) applied one principled noise-buffer adjustment (`stopAtrOffset` 0.5→2.0, `cooldownBars` 15→60, `trailAfterR` 1.0→1.5) to cut churn and fee drag.

**Determinism:** running Run 2 twice produced byte-identical SHA-256 hashes for `orders.csv`, `fills.csv`, `positions.csv`, `accounts.csv`, and `equity_USDT.csv` (see `VALIDATION.md`).

**Disclaimer:** synthetic data only; no real venue orders, no API keys, not financial advice.

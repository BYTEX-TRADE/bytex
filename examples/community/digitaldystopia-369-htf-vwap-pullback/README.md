# HTF Trend VWAP Band Pullback

An original BYTEX Engine v2 **multi-timeframe** strategy document (`strategy.json`): it trades 1-hour `BTCUSDT` pullbacks only when a higher-timeframe (`4h`) EMA trend filter confirms an uptrend, waits one bar after the stretch for a bullish confirmation bar, and manages positions with ATR-based stop-risk sizing and a 4R trend target rather than a tight mean-reversion scalp.

## Why distinct from the related VWAP/RSI entry

Public entry `#721` also combines VWAP and RSI, but it is a single-timeframe 1-minute trend-pullback template using `ind.vwap` as a trend filter, a 1.5×ATR stop, a 2R target, and a 3,000-bar sample. This document differs in mechanism and evidence:

- **Setup-to-trigger separation:** the VWAP-band stretch and RSI(7) condition arm a setup on bar `t`; `flow.delay` fires it on bar `t + 1`, where a bullish close (`close > open`) must confirm before entry. It does not buy the falling bar that creates the stretch.
- **Higher-timeframe gate:** a second 4h candle series feeds `htfBars → htfEma(50) → htfSlope(6)`, and entries require positive 4h slope. The 1h and 4h series are both declared in `backtest.json`; this is not a single-timeframe indicator stack.
- **Different stretch definition and risk geometry:** the setup uses the daily session VWAP lower band (`level.vwapBands`, width `1.8`, 48-hour deviation window) rather than a VWAP trend filter; risk is sized at `1.5%` to a `3.5×ATR` stop with a `4R` target and a breakeven trail after `+1.2R`, not a fixed 1.5×ATR/2R scalp.
- **Different evidence:** the reported run covers 2023–2025 Binance 1h and 4h bars (26,303 and 6,576 bars) with explicit fees, slippage, and out-of-sample 2025 reporting, rather than a 3,000-bar 1-minute sample.

## Why multi-timeframe and a 1-bar delay

Buying the exact bar that pierces a lower volatility band means buying into active selling. This graph separates the **setup bar** from the **trigger bar** using the `flow.delay` node:

1. **Setup bar (`t`):**
   - Close touches or pierces the daily VWAP lower band (`level.vwapBands`, deviation window `48` hours, width `1.8` standard deviations — note the engine's VWAP and band deviations reset at each UTC day boundary, so this is an intraday session VWAP stretch, not a rolling multi-day VWAP).
   - `RSI(7)` is at or below `38` (short-term pullback exhaustion without demanding extreme <20 washouts).
2. **Trigger bar (`t + 1`, via `flow.delay` with `bars = 1`):**
   - The delayed setup pulse fires on the next bar's close, gated by:
     - **4h uptrend regime (`htfBars` on the second candle series `htf`):** slope of the 4h `EMA(50)` (`ind.slope` with `lookback = 6`, `percent = true`) `> 0`. In 4h trend terms, positive multi-hour EMA slope means the higher-timeframe swing is rising.
     - **Bullish confirmation on the 1h trigger bar:** `close > open` (`cond.compare` between `bars:close` and `bars:open`).
     - **Risk guards pass:** loss-only cooldown (`12` bars) clear, daily loss limit (`2.5%` of balance) not breached, and `maxPositions = 1` satisfied (plus `onlyWhenFlat: true` on the order).

## Exits, position sizing, and risk management

- **Position sizing (`riskPercent`):** risks `1.5%` of balance at the protective stop distance (`close − 3.5 × ATR(14)` computed with `ind.math` and wired to `act.order.stop`). A `maxPercentOfBalance = 50%` ceiling bounds position notional on this cash-only, unleveraged spot account.
- **Position protection (`risk.exit`):**
  - Initial stop `3.5 × ATR(14)` below fill (wired from `ind.atr` period 14 on the primary 1h bars).
  - Profit target `4.0 R` (`target.unit = r`) — four times the initial entry-to-stop risk, giving the trade room to move a full multiple of the pullback's risk distance instead of scalping for 0.3% (which fees eat).
  - Breakeven trail: after `+1.2 R` unrealized profit, stop moves to entry + `0.1%` (`trail.to = breakeven`, `value = 0.1`) and never loosens.
  - Time stop: `96` bars (4 days on 1h) closes positions that have neither hit target nor stop.
- **Portfolio risk:** `risk.cooldown` (`12` bars = 12h after a losing close, `afterAnyClose: false`), `risk.dailyLoss` (`2.5%` of balance per UTC day), `risk.maxPositions` (`1` on this instrument).

## Market, multi-timeframe wiring, and data provenance

- **Instrument:** `bx-market:v2/SIM/BTCUSDT` (Binance spot OHLCV on simulated `SIM` cash venue; `instrument.json` committed).
- **Candle series in `strategy.json` and `backtest.json`:**
  - `main`: `bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider` (1h — drives document evaluation).
  - `htf`: `bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider` (4h — feeds `htfBars` → `htfEma` → `htfSlope`; **both series are declared in `backtest.json` `data`**, which multi-timeframe document backtests require so the catalog supplies both streams).
- **Window & bars:** 1h series has **26,303** bars (`2023-01-01T00:00:00Z` to `2025-12-31T23:00:00Z`); 4h series has **6,576** bars (`2023-01-01T00:00:00Z` to `2025-12-31T20:00:00Z`). Across 3 years Binance spot had exactly 1 missing 1h interval (1,096 days × 24 = 26,304 nominal 1h bars vs 26,303 observed — one exchange maintenance gap, left un-interpolated). All bars are genuine exchange prints, never interpolated.
- **Source (free, public, no API key):** Binance public monthly kline zips `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-YYYY-MM.zip` and `.../4h/BTCUSDT-4h-YYYY-MM.zip` for `2023-01`..`2025-12` (36 files each).
  - CSVs merged deterministically by `open_time` into UTC ISO `YYYY-MM-DDTHH:MM:SSZ` with columns `timestamp,open,high,low,close,volume`.
  - SHA-256 `data/BTCUSDT-1h-2023-2025.csv`: `7430a111d29742c4721452c587435e0362f4588e9ce7e2847ac11790c16afaa3`
  - SHA-256 `data/BTCUSDT-4h-2023-2025.csv`: `198682b37588a53299b347b2461c4a76250ee5d2596e203b9e3cc994bca943f6`

## Transaction costs and execution assumptions (`backtest.json`)

- Starting balances: `100,000 USDT` on `SIM` (`cash`, `netting`).
- Fees: `percent` rate `0.001` (**0.10% taker fee per side**) — deliberately conservative for 1h trading.
- Execution: `barExecution: ohlcPath`, `probFillOnLimit: 1.0`, `probSlippage: 1.0` (one-tick slip on 100% of market orders), `fillModelSeed: 42`, `closePositionsAtEnd: true` for both strategy and baseline.

## Parameter selection, out-of-sample verification, and baseline comparison

Parameters were chosen on **in-sample 2023–2024** by highest Sharpe over a small grid of VWAP band width, RSI threshold, ATR stop multiple, and R target (subject to ≥15 closed trades), then frozen and run on **out-of-sample 2025** and the full **2023–2025** window. Buy-and-hold baseline (`baseline-backtest.json` / `baseline-result.json`) uses the same 1h bars, `100,000 USDT` start, and 0.10% fee per side, investing 99.5% at bar 1 and liquidating at the end. All money figures in **USDT**.

| Window / Metric | Strategy | Buy & Hold baseline |
| --- | ---: | ---: |
| Full 2023–2025: closed positions | `185` (66 W / 119 L, win rate 35.68%) | `1` |
| Full: fills / total orders | `370` / `613` | `2` / `2` |
| Full: ending account value | **116604.51** | `527468.76` |
| Full: net PnL / return | `+16604.51` (**+16.60%**) | `+427468.76` (**+427.47%**) |
| Full: max drawdown | **17291.63 (15.43%)** | `263672.89 (34.74%)` |
| Full: commissions | `19757.12` | `627.10` |
| Full: Sharpe / Sortino | `0.397` / `0.628` | `1.182` / `1.882` |
| OOS 2025: return / max DD | **+0.19% / 9.21%** | **-7.31% / 34.66%** |
| OOS 2025: ending equity / closed trades | `100,186.37` USDT / `58` | `92,690.45` USDT / `1` |

In-sample only (2023–2024 catalog): `+15.18%` return, `15.43%` max drawdown, Sharpe `0.510`, `125` closed positions.

### Honest read — fees and opportunity cost matter on 1h

- **Buy-and-hold earns far higher raw return over 2023–2025** (`+427.47%` vs `+16.60%`) with similar Sharpe (`1.182` vs `0.397`).
- **Drawdown is less than half of buy-and-hold's** (`15.43%` vs `34.74%`), and **out-of-sample 2025 is slightly positive (`+0.19%`) while buy-and-hold lost `-7.31%`** (OOS max DD `9.21%` vs `34.66%`).
- **Commission drag is heavy:** `19757.12` USDT of fees on `185` closed positions (~`107` USDT per round trip on average position sizes). Lower-fee maker execution or a higher-tier fee schedule would materially improve net expectancy; conversely, higher slippage would erode it quickly. This is stated plainly rather than hidden by zero-fee assumptions.

## Reproduce the run

All commands run **from the repository root** (so `catalogPath: "./examples/community/digitaldystopia-369-htf-vwap-pullback/catalog"` and `documentPath: "./examples/community/digitaldystopia-369-htf-vwap-pullback/strategy.json"` resolve to the bundled files, matching the official community-strategy reproduction convention):

```sh
# 1. Validate the strategy document (standalone and against the bundled catalog)
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/digitaldystopia-369-htf-vwap-pullback/strategy.json --catalog examples/community/digitaldystopia-369-htf-vwap-pullback/catalog

# 2. Run the reported backtest -> writes ./reports/<runId>/result.json
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/digitaldystopia-369-htf-vwap-pullback/backtest.json --output ./reports

# 3. Run the buy-and-hold baseline -> writes ./reports-bh/<runId>/result.json
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/digitaldystopia-369-htf-vwap-pullback/baseline-backtest.json --output ./reports-bh
```

`backtest.json` also declares `outputDirectory: "./reports"` (`"./reports-bh"` for the baseline) when `--output` is omitted.

To rebuild `catalog/` from the committed source CSV files (`data/*.csv`, checksums above) instead of using the committed Parquet files, from the repository root:

```sh
python examples/community/digitaldystopia-369-htf-vwap-pullback/build-catalog.py --in-place
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/digitaldystopia-369-htf-vwap-pullback/backtest.json --output ./reports
```

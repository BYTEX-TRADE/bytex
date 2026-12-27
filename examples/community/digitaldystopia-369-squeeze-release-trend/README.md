# Volatility Squeeze Release Trend

An original BYTEX Engine v2 strategy document (`strategy.json`) that trades **volatility-compression releases**: it requires Bollinger bandwidth to sit in the bottom half of its own rolling distribution (z-score below zero) before a Donchian breakout is allowed, then confirms directional strength and volume participation before committing risk.

## Why distinct from related public entries

Several public entries also use volatility compression, but this document's gate and confirmation stack are different:

- **Versus raw-bandwidth squeeze entries** (for example `#2274`, which uses a fixed `bandwidth < 0.003` threshold and a 30-bar Donchian channel on 1-minute data): this strategy uses a scale-free 120-bar **z-score of bandwidth** (`<= -0.2`), a 40-bar Donchian breakout, an EMA(100) trend filter, and a 50-bar volume z-score confirmation on 4-hour bars. A fixed bandwidth threshold does not mean the same thing across markets or volatility regimes; the z-score gate is relative to the instrument's own recent distribution.
- **Versus Keltner-inside-Bollinger latch entries** (for example `#1655`): the compression test here is Bollinger bandwidth relative to its own history, not a Bollinger-inside-Keltner channel comparison, and the confirmation stack uses volume z-score rather than MFI.
- **Versus expanding-band squeeze entries** (for example `#2733`, which requires band width to be expanding and uses MACD/MFI): this entry requires bandwidth to be **below** its rolling mean before the breakout, and uses a Donchian breakout plus ADX/DI and volume z-score rather than an upper-band cross with MACD/MFI. The two ideas deliberately sit on opposite sides of the compression/expansion timing question.

The entry graph, parameter set, risk rules, and 2023–2025 Binance 4h dataset are therefore a distinct strategy rather than a parameter change to an existing example.

## Trading idea

Not every channel breakout is worth buying. Breakouts from narrow, compressed volatility regimes have room to expand; breakouts after volatility has already exploded often chase exhaustion. Rather than using a raw bandwidth percentage (which drifts structurally over years), this strategy normalizes bandwidth with its **rolling z-score** so "compressed" means compressed relative to the current regime.

1. **Volatility compression gate (`ind.bbands` `width` → `ind.zscore` over `zPeriod = 120` bars = 20 days on 4h):**
   - `bbWidthZ <= squeezeZ` (`-0.2`): current Bollinger bandwidth (`period 20, k 2.0`) must be at or below the 120-bar mean (below-average volatility).
2. **Breakout trigger (`ind.donchian`, period `40`, `excludeCurrent: true`):**
   - Close crosses above the prior 40-bar highest high (`cond.cross` `direction: above`). `excludeCurrent: true` is essential so the channel level is computed from completed prior bars and the current bar genuinely breaks it.
3. **Trend and strength filters:**
   - Long-term trend: `close > EMA(100)` (`ind.ema` on 4h).
   - Directional strength: `ADX(14) >= 15` and `+DI > -DI` (rejects breakouts into downward directional pressure).
   - Participation: z-score of bar volume over 50 bars (`ind.zscore` on `bars:volume`) `>= -1.0` — skips breakouts on abnormally dead volume without demanding a volume spike that often marks climax bars.

## Exits, position sizing, and risk management

- **Real stop-risk sizing (`riskPercent`):** each entry risks `2.0%` of account balance at its stop. The stop input price is computed explicitly on the graph (`close − 4.0 × ATR(14)` via two `ind.math` nodes wired to `act.order.stop`), and notional is capped at `80%` of balance (`maxPercentOfBalance`) on this unleveraged spot cash account.
- **Protective & trailing stop (`risk.exit`):**
  - Initial stop `4.0 × ATR(14)` below entry — wide enough to survive breakout retests on 4h bars.
  - Profit target `10.0 R` (`targetR`) as a far ceiling only; winners are meant to be managed by the trail and channel exit, not capped at a small R.
  - Trailing stop: activates at `+1.5 R` and trails `4.5 × ATR(14)` behind the close (never loosens).
  - Time stop: `360` bars (60 days on 4h) closes stale positions.
- **Channel exit (`act.close`):** position closes on a close below the prior 20-bar Donchian lower band (`donExit`, `excludeCurrent: true`) — a classic trend-following channel exit wired independently of the protective stops.
- **Portfolio guards:** `risk.cooldown` of `12` bars (48h) after losing closes only (`afterAnyClose: false`), `risk.dailyLoss` limit of `3.0%` of balance per UTC day, `risk.maxPositions = 1`, `onlyWhenFlat: true`.

## Market, dataset, and provenance

- **Instrument:** `bx-market:v2/SIM/BTCUSDT` (Binance spot `BTCUSDT` OHLCV mapped to simulated `SIM` cash venue). Instrument JSON committed at `instrument.json` (tick `0.01`, step `0.00001`, min quantity `0.00001`).
- **Candle series:** `bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider` (4h last-trade bars, bar-close evaluation).
- **Window & coverage:** 6,576 bars, `2023-01-01T00:00:00Z` through `2025-12-31T20:00:00Z` (exact calendar coverage including the 2024 leap day, zero missing 4h intervals).
- **Source (free, public, no API key):** Binance public monthly kline zips `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/BTCUSDT-4h-YYYY-MM.zip` for `2023-01`..`2025-12` (36 files).
  - `data/BTCUSDT-4h-2023-2025.csv` is the deterministic merge (deduplicated `open_time`, UTC ISO `YYYY-MM-DDTHH:MM:SSZ`, columns `timestamp,open,high,low,close,volume`).
  - SHA-256 of committed CSV: `{'BTCUSDT-4h-2023-2025.csv': '198682b37588a53299b347b2461c4a76250ee5d2596e203b9e3cc994bca943f6'}`.

## Transaction costs and execution assumptions (`backtest.json`)

- Starting balances: `100,000 USDT` (`SIM` cash account, `netting` OMS).
- Fee model: `percent` rate `0.001` (**0.10% taker fee per side** — realistic non-VIP Binance spot taker fee).
- Fill model: `barExecution: ohlcPath` (each bar walked open → nearer extreme → farther extreme → close, so protective stops and targets execute intrabar at their prices or worse per venue rules), `probFillOnLimit: 1.0`, `probSlippage: 1.0` (100% one-tick slippage on market orders), `fillModelSeed: 42`.
- `closePositionsAtEnd: true`: open positions are liquidated on the final simulated bar so strategy and baseline report realized cash endings on the exact same basis.

## Parameter selection and out-of-sample results

Parameters were selected on the **2023-01-01 to 2024-12-31 in-sample window** (best Sharpe over a coarse grid of squeeze thresholds, Donchian lengths, and ATR stop/trail multiples subject to ≥15 closed trades), then **frozen** and run once on **out-of-sample 2025** and on the full 2023–2025 dataset with no parameter overrides.

The committed `baseline-backtest.json` and `baseline-result.json` run a buy-and-hold baseline on the exact same 4h bars and cost assumptions (99.5% of USDT invested at bar 1, held until final liquidation). All money figures are **USDT**.

| Window / Metric | Strategy | Buy & Hold baseline |
| --- | ---: | ---: |
| Full 2023–2025: closed positions | `32` (11 W / 21 L, win rate 34.38%) | `1` (100%) |
| Full: fills / total orders | `64` / `116` | `2` / `2` |
| Full: ending account value | **137475.30** | `527361.82` |
| Full: net PnL / return | `+37475.30` (**+37.48%**) | `+427361.82` (**+427.36%**) |
| Full: max drawdown | **20176.01 (12.80%)** | `259393.50 (34.35%)` |
| Full: commissions | `3886.29` | `626.99` |
| Full: Sharpe / Sortino | `0.858` / `1.560` | `1.182` / `1.882` |
| OOS 2025: return / max DD | **-6.08% / 10.57%** | **-6.76% / 34.26%** |
| OOS 2025: ending equity / closed trades | `93,916.50` USDT / `9` | `93,244.29` USDT / `1` |

In-sample only (2023–2024 run on a catalog restricted to 2023–2024 bars): `+50.51%` return, `8.39%` max drawdown, Sharpe `1.480`, `21` closed trades, `42.9%` win rate.

### Honest read — what works and what does not

- **Buy-and-hold wins decisively on raw 3-year return** (`+427.36%` vs `+37.48%`) because 2023–2024 contained a strong directional Bitcoin bull market and a selective breakout filter is only invested a fraction of the time.
- **Risk reduction is large:** full-period max drawdown is **12.80% vs 34.35%** (about a third of buy-and-hold's drawdown).
- **Out-of-sample 2025 did not make money for either approach**, but the strategy lost less than buy-and-hold (**-6.08% vs -6.76%**) while drawing down **10.57% vs 34.26%** — in choppy 2025 markets, selective breakouts still suffered whipsaw losses (`22.2%` OOS win rate on `9` trades). We report that OOS weakness explicitly rather than tuning on 2025 to hide it.
- Low trade count (`32` closed trades over 3 years) means single trades carry meaningful weight; results are specific to Binance spot BTCUSDT 4h bars.

## Reproduce the run

All commands run **from the repository root** (so `catalogPath: "./examples/community/digitaldystopia-369-squeeze-release-trend/catalog"` and `documentPath: "./examples/community/digitaldystopia-369-squeeze-release-trend/strategy.json"` resolve to the bundled files, matching the official community-strategy reproduction convention):

```sh
# 1. Validate the strategy document (standalone and against the bundled catalog)
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/digitaldystopia-369-squeeze-release-trend/strategy.json --catalog examples/community/digitaldystopia-369-squeeze-release-trend/catalog

# 2. Run the reported backtest -> writes ./reports/<runId>/result.json
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/digitaldystopia-369-squeeze-release-trend/backtest.json --output ./reports

# 3. Run the buy-and-hold baseline -> writes ./reports-bh/<runId>/result.json
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/digitaldystopia-369-squeeze-release-trend/baseline-backtest.json --output ./reports-bh
```

`backtest.json` also declares `outputDirectory: "./reports"` (`"./reports-bh"` for the baseline) when `--output` is omitted.

To rebuild `catalog/` from the committed source CSV files (`data/*.csv`, checksums above) instead of using the committed Parquet files, from the repository root:

```sh
python examples/community/digitaldystopia-369-squeeze-release-trend/build-catalog.py --in-place
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/digitaldystopia-369-squeeze-release-trend/backtest.json --output ./reports
```

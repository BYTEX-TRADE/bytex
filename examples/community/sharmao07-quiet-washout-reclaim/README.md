# Quiet Washout Reclaim (`ETHUSDT`, 4h)

A pure JSON v2 strategy document (`strategy.json`, no C#) built by `sharmao07` for the BYTEX community strategy track.

## Version note

Version note: v1 was a volatility-squeeze breakout; it lost -10.37% over 48 trades (PF 0.58) on this dataset. I changed the entry logic once, to buying the reclaim after a below-band washout in the same quiet regime, because v1 bought extended prices and its breakeven trail truncated winners. Parameters were not swept; this is the single v2 run on the same data.

## Idea in plain words

Wait for Ethereum to be in a **quiet volatility regime** (Bollinger Bands tighter than their trailing 50-bar norm). Then wait for price to dip below the lower Bollinger Band and **close back above it** (a reclaim after a washout) with **above-average volume**. Enter **long only**, one position at a time, with a `1.5× ATR(14)` stop loss, a `1.5R` profit target, no breakeven trail, a 12-bar time stop, and a 12-bar cooldown after a loss.

No martingale. No averaging down.

## Market & timeframe

- **Instrument:** `bx-market:v2/SIM/ETHUSDT` (spot, `ETH` / `USDT`)
- **Candle series:** `bx-candle:v2/SIM/ETHUSDT/hour/4/last/provider` (`4h` last-traded bars)
- **Dataset:** Public Binance spot klines fetched from Binance's official market-data mirror `https://data-api.binance.vision/api/v3/klines`.
  - **Period:** `2025-01-01T00:00:00+00:00` to `2026-12-30T20:00:00+00:00` (`4,374` closed bars)
  - **Committed checksum (`data/ethusdt-4h.csv.sha256`):** `1a500f57490fca9ce87816626d4f370f1d877d0d2558ddae0879b1c6674d2646`
  - **Fees:** `0.10%` maker / `0.10%` taker (`0.001` / `0.001`)
  - **Starting balance:** `100,000 USDT` (`cash` account)
  - The raw CSV is not committed. `data/ethusdt-4h.csv.sha256` **is** committed and required so reviewers can verify they got the exact same file.

## Entry, exit & risk rules

All nodes are built-in `Bytex.Documents` v2.0 nodes (verified against `src/Bytex.Documents/Catalog/Types/*.cs`):

- **Quiet regime (`ind.bbands` + `ind.zscore` + `cond.compare`):**
  Bollinger Bands `(20, 2.0)` `width` fed into `ind.zscore(50)` must be `< -0.5`.
- **Washout reclaim trigger (`cond.cross`):**
  `data.bars:close` crosses **above** `bb:lower` on bar close (`confirm: "barClose"`).
- **Volume confirmation (`data.bars:volume` + `ind.zscore` + `cond.compare`):**
  `ind.zscore(20)` of bar volume must be `> 0.5`.
  *(Note: `ind.sma` accepts `bars` only, not an arbitrary volume series, so `ind.zscore` on `data.bars:volume` is the exact built-in node used.)*
- **Single position & cooldown (`risk.maxPositions` + `risk.cooldown`):**
  Max 1 open position on this instrument; `12`-bar (48h) cooldown after any losing trade (`afterAnyClose: false`).
- **Stop, sizing, target & time stop (`ind.atr` + `ind.math` + `act.order` + `risk.exit`):**
  - Initial stop price computed once as `close - 1.5 * ATR(14)` via `ind.math` and wired into **both** `act.order:stop` and `risk.exit:stopLevel`.
  - Position size: `riskPercent = 0.5%` of balance at risk to the stop, capped at `maxPercentOfBalance = 15%` of free balance, `onlyWhenFlat: true`, long only.
  - Take-profit target: **`1.5R`** (`1.5 ×` entry-to-stop distance).
  - Trailing stop: **disabled** (`trail.enabled: false`).
  - Time stop: closes the trade after **`12` bars** (48 hours) if neither stop nor target hits.

## Real backtest result (single v2 run, untuned)

Produced by `Bytex.Cli backtest` on Engine `1.0.3` (`.NET 10.0.405`), saved in [`result.json`](result.json):

| Metric | Value (USDT) |
| --- | --- |
| Period | `2025-01-01T00:00:00Z` → `2026-12-30T20:00:00Z` (`4,374` closed 4h bars) |
| Runtime | `0.469s` |
| Starting balance | `100,000.00 USDT` |
| Ending balance | `97,108.37 USDT` |
| Total PnL | **`-2,891.63 USDT` (`-2.89%`)** |
| Fees paid | `404.68 USDT` |
| Orders / Closed positions | `47` orders / `15` closed positions (`0` open) |
| Win rate | `20.0%` (`3` winners / `12` losers) |
| Avg trade duration | `1d 02:56:00` |
| Max drawdown | `4,849.72 USDT` (`4.80%`) |
| Sharpe / Sortino | `-0.84` / `-1.10` |
| Profit factor / Expectancy | `0.41` / `-192.78 USDT` |

**Honest takeaway:** Compared to v1 (`-10.37%`, `48` trades, `11.36%` max drawdown, `2,127.61 USDT` fees), v2 cut trade frequency, fees, total loss, and drawdown roughly in half–three quarters, but still lost money (`-2.89%`, PF `0.41`) over this 2025–2026 ETH sample. Only `3` of `15` trades hit the `1.5R` target. Parameters were not swept; this single run is reported honestly as produced by the engine.

## Limitations

- **Small sample:** Only `15` closed trades across the two-year window. That is weak statistical evidence; a handful of trades can swing every metric.
- **Low win rate and negative expectancy:** `20.0%` win rate (`3` winners, `12` losers) with `-192.78 USDT` expectancy per trade and `0.41` profit factor. This strategy is not profitable on this sample.
- **Single market, timeframe, and period:** Tested only on `ETHUSDT` `4h` spot bars from `2025-01-01` through `2026-12-30`. Results could differ on other symbols, timeframes, or market regimes.
- **Simplified execution assumptions:** Fixed `0.10%` maker/taker fees with **no slippage** modeled; real live fills may perform worse than the backtest.

## How to reproduce

From this directory (`examples/community/sharmao07-quiet-washout-reclaim/` or `~/bytex-hackathon/strategy/sharmao07-quiet-washout-reclaim/`), pointing `CLI` at your `bytex/src/Bytex.Cli`:

```bash
CLI=~/bytex-hackathon/repo/src/Bytex.Cli

# 1. Fetch public ETHUSDT 4h data into a temp file and verify against the committed checksum
#    (fails loudly and refuses to overwrite if SHA-256 does not match)
python3 fetch_data.py ./data

# 2. Build local catalog
dotnet run --project "$CLI" -- catalog add-instrument --path ./data/catalog --file ./instrument.json
dotnet run --project "$CLI" -- catalog import-csv --path ./data/catalog --file ./data/ethusdt-4h.csv \
  --kind bars --instrument bx-market:v2/SIM/ETHUSDT \
  --candle-series bx-candle:v2/SIM/ETHUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

# 3. Validate strategy document against catalog (must report 0 warnings)
dotnet run --project "$CLI" -- documents validate --document ./strategy.json --catalog ./data/catalog

# 4. Run the backtest and copy the engine's result.json into this directory
dotnet run --project "$CLI" -- backtest --config ./backtest.json --output ./reports
cp ./reports/sharmao07-quiet-washout-reclaim-ethusdt-4h/result.json ./result.json
```

## Out-of-sample check (BTCUSDT 4h)

To check whether the rules generalize beyond `ETHUSDT` without tuning anything, I ran the exact same strategy logic on **BTCUSDT 4h** over the same closed-candle window (`2025-01-01T00:00:00Z` to `2026-12-30T20:00:00Z`, `4,374` bars, SHA-256 `4c1fa0272fd0894afe5a9b6f602ef9292ccda68cf59f1142af02de910446b566`), same starting balance (`100,000 USDT`), same `0.10%` maker/taker fees, and **zero parameter, node, or edge changes** (`strategy-btcusdt.json` changes only `id`, `name`, `description`, `tags`, and `marketKey` to `bx-market:v2/SIM/BTCUSDT`).

| Metric | ETHUSDT 4h (primary) | BTCUSDT 4h (out-of-sample) |
|---|---:|---:|
| Orders | 47 | 39 |
| Closed positions | 15 (0 open) | 12 (0 open) |
| Win rate | 20.0% (3W / 12L) | 16.7% (2W / 10L) |
| Ending balance | 97,108.37 USDT | 98,027.23 USDT |
| Net PnL | -2,891.63 USDT (-2.89%) | -1,972.77 USDT (-1.97%) |
| Fees paid | 404.68 USDT | 355.52 USDT |
| Max drawdown | 4,849.72 USDT (4.80%) | 1,976.85 USDT (1.98%) |
| Sharpe / Sortino | -0.84 / -1.10 | -1.26 / -1.43 |
| Profit factor | 0.41 | 0.19 |
| Expectancy | -192.78 USDT | -164.40 USDT |

**Interpretation:** The out-of-sample BTCUSDT run lost money in the same way (low win rate, negative expectancy, small trade count), confirming that this exact parameter set does not have a positive edge on either pair without further research.

Validation & result files for the out-of-sample run are included alongside the primary submission: `instrument-btcusdt.json`, `strategy-btcusdt.json`, `backtest-btcusdt.json`, `result-btcusdt.json`, and `data/btcusdt-4h.csv.sha256`.

## AI disclosure

I used an AI coding assistant to inspect the `Bytex.Documents` catalog, write `strategy.json`, `instrument.json`, `backtest.json`, `fetch_data.py`, the BTCUSDT out-of-sample files, and this README, and run validation and both single backtests. All validation output, checksums, and numbers in `result.json` and `result-btcusdt.json` are real outputs from `Bytex.Cli` and `data-api.binance.vision`. I ran and verified these outputs myself on my machine.

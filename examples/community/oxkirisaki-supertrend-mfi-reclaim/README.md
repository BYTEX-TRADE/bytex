# Supertrend + MFI Volume Pullback Reclaim

An original version 2 strategy document for Bytex that enters long pullbacks inside confirmed uptrends using **Supertrend**, **ADX**, **9-bar EMA reclaim**, and **Money Flow Index (MFI)**, protected by a Supertrend-anchored ATR stop, 2.5R target, breakeven trail after 1R, 180-bar time stop, post-loss cooldown, and daily loss limit.

## Trading Idea

Trend-following entries on breakouts often suffer from late fills and wide stops. This strategy waits for a confirmed bullish trend and enters when a short-term pullback reclaims momentum without being volume-overbought:

- **Market:** `bx-market:v2/SIM/BTCUSDT` (spot cash account)
- **Timeframe:** 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Direction:** Long-only (`onlyWhenFlat: true`)

### Entry Conditions (all required on bar close)

1. **Macro trend regime:** `ind.supertrend(10, 2.5)` direction is bullish (`direction > 0`).
2. **Trend strength filter:** `ind.adx(14)` is above `18` (`adxMin`) to avoid low-momentum chop.
3. **Pullback reclaim:** Bar close crosses above `ind.ema(9)` (`confirm: "barClose"`).
4. **Volume exhaustion cap:** `ind.mfi(14)` is below `55` (`mfiCap`), confirming the bounce still has room before becoming overbought.
5. **Risk gates:** Both `risk.cooldown` (15 bars after a losing close) and `risk.dailyLoss` (2% of free quote balance per UTC day) must allow entry.

### Position Sizing & Exit Rules

- **Position sizing:** `riskPercent` mode risking `0.5%` of account equity per trade against the Supertrend stop level, **capped by `maxNotional = 4000` USDT** (4% of the 100,000 USDT starting balance).
  - On 1-minute bars the Supertrend stop sits only a small fraction of a percent below the entry, so uncapped 0.5% risk sizing would stake nearly the whole balance on each trade. The notional ceiling is the bound the sizing documentation recommends for exactly this case.
  - The synthetic 1-minute bars carry `1`–`11` BTC of volume and the simulated venue fills at most 10% of bar volume per bar, so the ceiling keeps each entry at roughly `0.07`–`0.08` BTC (below the smallest per-bar participation budget of `0.1` BTC). Entries therefore fill in a single fill instead of being sliced across many bars.
- **Stop-loss:** Anchored to the active `ind.supertrend` value with a `0.5 × ATR(14)` buffer.
- **Take-profit:** Fixed `2.5R` target.
- **Trailing stop:** Moves to breakeven (`0R`) once unrealized profit reaches `1R`.
- **Time stop:** Closes any position still open after `180` bars (3 hours).

## Reproducing the Backtest

Verified on Bytex Engine commit `0cc833d` with .NET SDK `10.0.405`.

### 1. Generate the deterministic synthetic catalog

`Bytex.Examples` ships a deterministic random-walk generator (`TestData.RandomWalkBars`, fixed built-in seed `7`, 5,000 one-minute `SIM/BTCUSDT` bars from `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

### 2. Validate the strategy document

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/oxkirisaki-supertrend-mfi-reclaim/strategy.json \
  --catalog ./catalog
```

Expected output:

```text
Supertrend + MFI Volume Pullback Reclaim: valid (0 warnings)
```

### 3. Run the backtest

```sh
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/oxkirisaki-supertrend-mfi-reclaim/backtest.json \
  --output ./reports
```

The Engine writes `reports/oxkirisaki-supertrend-mfi-reclaim/result.json`, which matches the submitted `result.json` on every deterministic field. Only `runStarted`, `runFinished` and `elapsedSeconds` (wall-clock metadata) differ between runs.

## Reported Figures (`result.json`)

Starting balances: `100,000.00 USDT` and `1.00 BTC` on simulated venue `SIM` (cash account, netting, default taker fee `0.1%`, 10% bar-volume participation model).

| Metric | Value | Unit / Currency |
| --- | ---: | --- |
| Iterations | `5,000` | 1-minute bars |
| Total orders | `91` | orders (29 market buys, 29 protective stops, 29 take-profit limits, 4 market exits) |
| Total fills | `58` | fills |
| Volume-bounded partial fills | `0` | `participation.boundedFills = 0`, `boundedQuantity = 0` |
| Total positions | `29` | 29 closed, 0 open at end of window |
| Winners / Losers | `9 / 20` | 31.03% win rate |
| Ending USDT balance | `99,853.51857714` | USDT |
| Ending BTC balance | `1.000000` | BTC |
| Realized PnL | `-146.48142286` | USDT |
| Unrealized PnL | `0.00` | USDT |
| Total PnL | `-146.48142286` | USDT (`-0.15%`) |
| Total commissions | `232.13985346` | USDT |
| Max drawdown | `197.40921869` | USDT (`0.20%`) |
| Profit factor | `0.5661` | ratio |

> **Note on synthetic data & fees:** `write-sample-catalog` generates a synthetic random walk with no persistent trend, so a trend-pullback strategy has no edge to capture and commissions (about `232 USDT`) dominate the net result. The strategy logic and parameters were not tuned to this dataset; only the position sizing ceiling was set so that order sizes are proportional to the simulated 1-minute liquidity. Results are reported as produced by the Engine.

## Files

- `strategy.json` — Version 2 strategy document
- `backtest.json` — Runnable CLI backtest configuration
- `result.json` — Engine output from the exact commands above (verified identical across two consecutive runs apart from wall-clock metadata)

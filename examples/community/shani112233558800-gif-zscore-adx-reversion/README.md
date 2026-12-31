# Z-Score ADX-Filtered Mean Reversion (Risk-Guarded)

- **Author:** `@shani112233558800-gif`
- **Strategy ID:** `zscore-adx-reversion-guarded` (schema v2.0)
- **Files:** `strategy.json`, `backtest.json`, `result.json`

## What It Does

Buys statistical oversold dips on 1-minute `SIM/BTCUSDT` bars when:
1. The 40-bar close Z-score (`ind.zscore`) falls below `-1.8`, **and**
2. `ADX(14)` (`ind.adx`) stays below `28` (non-trending / ranging regime filter), **and**
3. Both risk gates allow entry:
   - `risk.dailyLoss`: `1.5%` daily realized loss halt (`percentOfBalance`)
   - `risk.cooldown`: `15`-bar cooldown after any losing trade (`afterAnyClose: false`)

Position protection (`risk.exit`):
- Initial stop: `2.0 × ATR(14)` below entry
- Profit target: `1.5R`
- Breakeven trail: enabled after `0.8R` (`to: breakeven`, `value: 0`)
- Time stop: `45` bars

## Validation & Backtest Environment

- **Commit:** `47857be` (branch `zscore-adx-reversion`)
- **OS / Runtime:** `Ubuntu 26.04.1 LTS` / `.NET 10.0.405` (GitHub Actions `ubuntu-latest`)
- **Verification Run:** https://github.com/shani112233558800-gif/bytex/actions/runs/52890142923
- **Catalog:** `write-sample-catalog ./catalog 5000` (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **CLI Validation:** `Z-Score ADX-Filtered Mean Reversion (Risk-Guarded): valid (0 warnings)`

## Backtest Results vs Shipped `ema-cross` Baseline

Period: `2025-01-01T00:01:00.0000000Z` → `2025-01-04T11:20:00.0000000Z` (5,000 synthetic 1-minute bars; starting balances `1,000,000.00 USDT`, `10.00 BTC`).

| Metric | `zscore-adx-reversion-guarded` | Shipped `ema-cross` (`1ac13c11`) |
| --- | ---: | ---: |
| Runtime | `0.5264522s` (`0.526s`) | `0.2412874s` (`0.241s`) |
| Orders | `135` | `178` |
| Positions (closed / open) | `43` (`43` / `0`) | `86` (`86` / `0`) |
| Long / Short positions | `43` / `0` | — |
| Win rate (Winners / Losers) | `23.3%` (`10` / `33`, `0` BE) | `22.1%` (`19` / `67`) |
| Ending balance (USDT) | `998,606.41738582` | `997,033.61810062` |
| Realized P&L (USDT) | `-1,393.58261418` (`-0.14%`) | `-2,966.38189938` (`-0.30%`) |
| Unrealized P&L (USDT) | `0.00` | `0.00` |
| Fees (USDT) | `1,145.89292491` | `4,544.11309143` |
| Max drawdown (USDT) | `1,400.80695759` (`0.14%`) | `3,103.47734354` (`0.31%`) |
| Sharpe ratio | `-26.28` (`-26.27904018655685`) | `-12.98` |
| Sortino ratio | `-14.07` (`-14.065984455270494`) | `-11.02` |
| Profit factor | `0.21` (`0.2064565510972745566956890797`) | `0.48` |
| Expectancy (USDT) | `-32.41` (`-32.408898004186046511627906977`) | `-34.49` |
| BTC balance (start / end) | `10.00` / `10.00` (unchanged) | `10.00` / `10.00` (unchanged) |
| Total events / Faulted | `648` / `[]` | — |

Additional trade stats from `result.json`:
- `winRate`: `0.2325581395348837209302325581`
- `averageWinner`: `36.256900689` / `largestWinner`: `45.74583250`
- `averageLoser`: `-53.21671579` / `largestLoser`: `-73.61262500`
- `averageReturn`: `-0.0024632013721253796179152327`
- `averageDurationSeconds`: `1391.1627906` (`00:23:11.1627906`)

Compared to the shipped `ema-cross` baseline on the same synthetic catalog, the ADX regime filter and risk guards halved trade count (`43` vs `86`), cut commissions by ~75% (`1,145.89` vs `4,544.11 USDT`), and cut max drawdown and total loss by >50% (`1,400.81` vs `3,103.48 USDT`; `-1,393.58` vs `-2,966.38 USDT`).

## Notes & Disclosures

- **Synthetic data disclaimer:** Results above were generated on synthetic sample bars created by `Bytex.Examples -- write-sample-catalog ./catalog 5000`. Synthetic data is for engine/workflow verification only and does **not** represent live market performance or financial advice.
- **AI disclosure:** AI tools were used to assist in drafting the strategy JSON, README, and GitHub Actions verification workflow. All build, validation, and backtest commands were executed on GitHub Actions against this repository and verified verbatim from the run output.

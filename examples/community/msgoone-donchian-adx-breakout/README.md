# Donchian ADX breakout (BTCUSDT 4h)

Long-only trend breakout as a Bytex strategy document (schema 2.0, no C#).

## Idea

Most Donchian breakouts fail in chop. This document only takes the breakout
when three trend checks agree: price is above its 200-bar EMA (regime),
ADX(14) is above 20 with +DI above -DI (directional strength), and the close
crosses the prior 40-bar Donchian upper band. There is no fixed target: a
3.5 ATR trailing stop lets a real trend run and cuts the trade when it
stalls. After a losing close the strategy sits out 30 bars instead of
re-entering the same chop.

## Rules

- **Market / timeframe:** BTCUSDT, 4-hour bars.
- **Entry:** close crosses above the prior 40-bar Donchian upper band
  (`excludeCurrent: true`, confirmed at bar close), close above EMA(200),
  ADX(14) > 20, +DI > -DI, cooldown not active, only when flat.
- **Stop:** Donchian lower band minus 0.5 ATR(14) (`risk.exit`, level anchor).
- **Exit:** no fixed target; stop trails 3.5 ATR(14) behind the bar close.
- **Sizing:** `riskPercent` 1% of balance per trade against the stop distance.
- **Cooldown:** no entry for 30 bars after a losing position closes.

## Data

- Source: Gate.io public spot candlesticks API
  (`GET /api/v4/spot/candlesticks?currency_pair=BTC_USDT&interval=4h`),
  paged backwards in 1,000-bar windows, closed bars only.
- Window: 8,999 bars, 2022-11-09 16:00 UTC to 2026-12-18 08:00 UTC.
- CSV SHA-256: `06b823567ef54d0e1a9176de3ecdb4a3806e7548f4d5030fd1b038303f006685`
  (data itself is not redistributed; re-fetch from the endpoint above).
- Instrument: local SIM BTCUSDT definition (price increment 0.01, size
  increment 0.000001, maker/taker fee 0.1%), imported with
  `catalog add-instrument`; bars imported with `catalog import-csv`
  (`--kind bars --timestamp-format unix_s`, candle series
  `bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider`).

## Reproduce

Engine 1.0.1, commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`,
.NET SDK 10.0.405. Run from the repository root, with the catalog imported
at `./catalog` as described above; paths in `backtest.json` are relative
to the repository root.

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/msgoone-donchian-adx-breakout/strategy.json \
  --catalog ./catalog
# Donchian ADX breakout: valid (0 warnings)

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/msgoone-donchian-adx-breakout/backtest.json \
  --output ./reports
```

## Result (100,000 USDT cash account, fees included)

From `result.json` (the engine's own output; a rerun reproduced every figure
exactly, only run timestamps differed):

- 8,999 bars; 98 orders; 49 positions, all closed
- Win rate 42.9% (21 winners, 28 losers)
- Ending balance **129,097.69 USDT (+29.10%)**
- Commissions 1,842.52 USDT
- Max drawdown 5,624.68 USDT (4.18%)
- Sharpe 1.17, Sortino 2.43, **profit factor 3.05**, expectancy 593.83 USDT

Update note: this submission was originally backtested on engine commit
`a0e400c`, where the same document, data and config returned +33.96%
(profit factor 3.98, max drawdown 3.02%). The figures above are regenerated
on Engine 1.0.1 following its migration guidance to regenerate reference
backtests when upgrading; the drop comes from the 1.0.1 replay changes
(candle-close slippage toward the adverse extreme, sizing on the signal
price, corrected partial-stop execution), not from any change to the
strategy, data or fees. All robustness tables below are also regenerated
on 1.0.1.

## Robustness (same data and fees, one change at a time)

Parameter neighbourhood — every neighbour stays strongly profitable, so the
result is not a single lucky parameter point:

| change | PnL | Max DD | Profit factor |
| --- | --- | --- | --- |
| lookback 35 / 45 | +30.43% / +25.85% | 3.40% / 4.74% | 3.13 / 2.82 |
| **lookback 40 (submitted)** | **+29.10%** | **4.18%** | **3.05** |
| adxMin 18 / 22 | +25.13% / +26.94% | 4.18% / 4.19% | 2.43 / 2.74 |
| trail 3.0 / 4.0 ATR | +27.61% / +31.42% | 3.72% / 3.34% | 3.09 / 3.21 |
| cooldown 12 / 45 bars | +30.36% / +28.07% | 3.62% / 3.99% | 3.25 / 3.06 |
| EMA gate 150 / 250 | +28.54% / +30.76% | 4.18% / 4.18% | 2.95 / 3.26 |

Split-period check (each segment run standalone from 100,000 USDT, same
document and fees; segment PnL is equity return, so the first two segments
include one position still open at the segment end) — positive in every
segment, strongest early, weakest in the most recent year:

| segment | PnL | Max DD | Profit factor | Win rate |
| --- | --- | --- | --- | --- |
| 2022-11-09 to 2023-11-09 | +15.64% | 3.03% | 3.38 | 60.0% |
| 2023-11-09 to 2024-11-09 | +5.46% | 2.29% | 4.34 | 50.0% |
| 2024-11-09 to 2025-11-09 | +1.06% | 1.60% | 1.53 | 38.5% |
| 2025-11-09 to 2026-12-18 | +0.36% | 4.18% | 1.08 | 15.4% |

Fee stress: doubling fees to 0.2% still returns +27.17% (PF 2.80);
tripling to 0.3% returns +25.28% (PF 2.58).

Honest caveats: 49 trades is a small sample, parameters were selected from a
small grid on this same window (in-sample), the window is one asset in a
mostly rising market, and a long-only breakout will bleed in a prolonged
downtrend — the EMA gate, ADX filter and cooldown reduce that, they do not
remove it. Recent-segment performance is much weaker than the early years:
the most recent segment is barely positive (+0.36%, PF 1.08, win rate
15.4%) under the stricter 1.0.1 replay rules.

AI disclosure: AI tools were used to write the document and this README;
validation and every backtest above were run for real and are reproducible
with the commands given.

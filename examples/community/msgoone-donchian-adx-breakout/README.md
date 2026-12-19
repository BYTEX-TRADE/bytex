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

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.405.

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
- Win rate 44.9% (22 winners, 27 losers)
- Ending balance **133,963.37 USDT (+33.96%)**
- Commissions 1,894.88 USDT
- Max drawdown 4,176.38 USDT (3.02%)
- Sharpe 1.35, Sortino 2.89, **profit factor 3.98**, expectancy 693.13 USDT

## Robustness (same data and fees, one change at a time)

Parameter neighbourhood — every neighbour stays strongly profitable, so the
result is not a single lucky parameter point:

| change | PnL | Max DD | Profit factor |
| --- | --- | --- | --- |
| lookback 35 / 45 | +33.89% / +32.23% | 3.00% / 3.12% | 3.60 / 4.02 |
| **lookback 40 (submitted)** | **+33.96%** | **3.02%** | **3.98** |
| adxMin 18 / 22 | +29.71% / +32.86% | 3.02% / 3.38% | 2.98 / 3.79 |
| trail 3.0 / 4.0 ATR | +32.42% / +34.52% | 3.16% / 2.67% | 4.02 / 3.75 |
| cooldown 12 / 45 bars | +32.21% / +32.56% | 4.20% / 3.02% | 3.46 / 3.95 |
| EMA gate 150 / 250 | +33.48% / +34.15% | 3.02% / 3.60% | 3.85 / 3.89 |

Split-period check (each segment run standalone from 100,000 USDT, same
document and fees) — positive in every segment, strongest early, weakest in
the most recent year:

| segment | PnL | Max DD | Profit factor | Win rate |
| --- | --- | --- | --- | --- |
| 2022-11 to 2023-11 | +18.00% | 1.84% | 9.94 | 63.6% |
| 2023-11 to 2024-11 | +8.52% | 2.15% | 7.93 | 60.0% |
| 2024-11 to 2025-12 | +1.62% | 1.51% | 2.05 | 41.7% |
| 2025-12 to 2026-12 | +1.93% | 3.02% | 1.53 | 25.0% |

Fee stress: doubling fees to 0.2% still returns +31.95% (PF 3.60);
tripling to 0.3% returns +29.97% (PF 3.27).

Honest caveats: 49 trades is a small sample, parameters were selected from a
small grid on this same window (in-sample), the window is one asset in a
mostly rising market, and a long-only breakout will bleed in a prolonged
downtrend — the EMA gate, ADX filter and cooldown reduce that, they do not
remove it. Recent-segment performance is much weaker than the early years.

AI disclosure: AI tools were used to write the document and this README;
validation and every backtest above were run for real and are reproducible
with the commands given.

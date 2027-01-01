# Session-handoff momentum

Author: GitHub `ZhangHaozhi001` · Discord `1994726` · DoraHacks `ZhangHaozhi001`

Long-only BTCUSDT strategy document (Engine version 2 format) that only
enters during the Asia-to-Europe session handoff and refuses to trade the
rest of the day.

## Idea

The first hours after the European open are when overnight Asian positioning
meets fresh European flow. This strategy treats 07:00 UTC as the session
boundary and only allows entries in the first 180 minutes after it, and only
when three independent conditions agree:

1. **Trend** — the one-minute close is above the 720-minute (12-hour) EMA.
2. **Momentum** — the 240-minute (4-hour) rate of change is above +0.3%.
3. **Volatility awake** — ATR(60) divided by the trend EMA is above 0.0005,
   so entries are skipped while the market is dormant.

Outside the window the document places no orders at all, however strong the
signal. That time gate is the strategy; the indicators only decide which
handoffs are worth taking.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated venue)
- Input: one-minute bars, `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- Direction: long only, one position at a time (`onlyWhenFlat`)

## Entry, exit, sizing, risk

- Entry: market buy when all four conditions (window, trend, momentum,
  volatility) are true on a bar close.
- Sizing: 25% of free quote balance per entry (`percentOfBalance`).
- Stop: 0.6% below entry. Target: 1.5R. After +1R the stop trails to
  breakeven. Time stop: 480 bars (8 hours), so a handoff trade never becomes
  an overnight position by accident.
- Fees are the venue's: 0.1% maker / 0.1% taker on the SIM instrument.

All thresholds are document parameters (`windowMinutes`, `trendEma`,
`rocPeriod`, `rocThreshold`, `atrPeriod`, `minAtrRatio`, `sizePercent`,
`stopPercent`, `targetR`) and can be swept without editing the graph.

## Data

Generated data, fully reproducible. The catalog is the Engine's own sample
generator: deterministic seeded random walk (seed 7, start price 50,000),
60,000 one-minute bars from 2025-01-01T00:01Z to 2025-02-11T16:00Z.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/zhanghaozhi001-session-handoff-momentum/catalog 60000
```

**Honesty note:** this is synthetic data, not market history, and the
generator's random walk has a slight upward drift bias
(`(random - 0.48) * price * 0.002` per bar in `TestData.RandomWalkBars`).
A long-only strategy is flattered by that bias. The figures below prove the
document runs end to end and is reproducible; they are not evidence of an
edge on real BTCUSDT data. Fees consumed 23,884.58 USDT of the gross move,
which is the main cost to attack before any live use.

## Reproduce

Engine commit `3019939` (BYTEX-TRADE/bytex), .NET SDK 10.0.405, Ubuntu 24.04.
From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/zhanghaozhi001-session-handoff-momentum/catalog 60000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/zhanghaozhi001-session-handoff-momentum/strategy.json --catalog examples/community/zhanghaozhi001-session-handoff-momentum/catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/zhanghaozhi001-session-handoff-momentum/backtest.json --output ./reports
```

`backtest.json` starting balances are 1,000,000 USDT + 10 BTC, netting cash
account, `ohlcPath` bar execution. The Engine writes
`reports/session-handoff-momentum/result.json`; the copy submitted here is
that file. Rerunning reproduces every figure below exactly (verified twice).

## Result (USDT)

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z → 2025-02-11T16:00Z (60,000 bars) |
| Orders / positions | 141 / 47 (all closed) |
| Win rate | 61.7% (29 winners, 18 losers) |
| Ending balance | 1,024,536.84 USDT |
| Realized PnL | +24,536.84 USDT (+2.45%) |
| Commissions | 23,884.58 USDT |
| Max drawdown | 7,674.84 USDT (0.75%) |
| Profit factor | 1.86 |
| Expectancy | +522.06 USDT per position |
| Avg position duration | 1h 58m |

`result.json` is the full Engine output (10,848,531 bytes,
sha256 `8c3958ebff7b0dd2…`); key fields for a quick check are below.
Reviewer check figures in `result.json`: `totalOrders` 141,
`totalPositions` 47, USDT `endingBalance` 1024536.83906262,
`maxDrawdown` 7674.84102778. Currency is USDT throughout; BTC balance is
unchanged at 10.

## Real-data validation (supplementary, Python replica)

`real_data_backtest.py` in this folder fetches public BTCUSDT 15-minute
klines from Binance's public data API (no key) and runs the same rules
scaled from 1m to 15m bars (window 12 bars, EMA48, ROC16, ATR4, 32-bar
time stop, 25% sizing, 0.1% fee per side). Full output:
`real-data-validation.json`. Headline findings, 2025-01-01 to 2027-01-01
(70,081 bars; buy-and-hold −47.21% over the window):

| Test | Trades | Net PnL (USDT) | Fees (USDT) | PF |
| --- | ---: | ---: | ---: | ---: |
| Base rules, real data | 479 | −162,138.26 | 218,820.19 | 0.63 |
| Same, zero fees | 479 | +64,695.38 | 0 | 1.19 |
| Same, 0.02% fee/side | 479 | +14,889.90 | 48,093.87 | 1.04 |
| Placebo boundary 01:00 UTC | 500 | −187,858.40 | 227,078.79 | 0.57 |
| Placebo boundary 13:00 UTC | 812 | −345,927.16 | 332,438.48 | 0.52 |
| Placebo boundary 19:00 UTC | 551 | −269,779.28 | 238,887.74 | 0.46 |
| No session gate (all day) | 3,057 | −799,798.95 | 800,373.46 | 0.52 |

What this does and does not show:

- **The synthetic profit was mostly drift.** Re-running the generator
  shape with the drift removed (bias 0.50 instead of 0.48, 5 seeds)
  flips mean PnL from +52,118.16 to −18,763.67 USDT. The Engine result
  above is a reproducibility proof, not an edge claim.
- **The session gate itself carries signal.** 07:00 UTC is the
  least-bad boundary of the four tested and far better than trading all
  day; pre-fee, the base rules are profitable on real data (PF 1.19).
- **Fees kill it at taker rates.** At 0.1%/side the strategy loses
  16.21% over two years (still far less than buy-and-hold's −47.21%).
  Break-even sits near 0.03%/side. Sensitivity over ROC threshold
  (0/0.3/0.6/1.0%) × window (120/180/240m) is monotone — stricter and
  narrower loses less (best cell ROC 1.0%/120m: 113 trades,
  −36,539.65 USDT, PF 0.66) — but no tested cell is profitable at
  taker fees, so parameters were **not** re-fitted to the best cell;
  the submitted document keeps its a-priori values. The honest fix is
  a lower-fee venue or far lower turnover, not signal tweaks — note the
  SIM venue charges 0.1% for maker and taker alike, so maker execution
  alone does not fix it here. That fee experiment is the first thing any
  live version should run.
- Split-half (each half restarts from 1,000,000 USDT, so halves do not
  sum to the full run): −99,131.89 USDT (first year, 231 trades) vs
  −71,562.30 USDT (second, 247 trades), same sign both halves; no
  single-regime artifact. Per-trade expectancy also favours 07:00
  (−338.49 USDT) over the placebo boundaries (−375.72 / −426.02 /
  −489.62 USDT), so the ranking is not just a trade-count effect.
  Exposure note: this strategy holds 25% sizing intermittently, so the
  buy-and-hold comparison is context, not a like-for-like benchmark.

## Limitations

- Engine result uses synthetic, drift-biased data (see above); the
  real-data replica is Python, 15m bars, and approximates intrabar
  stop/target ordering (stop first when both touch).
- One symbol, one session boundary; parameters were set a priori, not
  fitted, and the sensitivity grid shows no profitable taker-fee cell.
- 25% sizing with 0.1% taker fees makes commissions exceed net PnL in
  every test above; a lower-fee venue is unproven here.
- AI was used to draft this document and README; every figure was produced
  by running the Engine commands above or `real_data_backtest.py`.

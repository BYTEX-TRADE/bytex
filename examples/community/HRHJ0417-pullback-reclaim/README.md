# Pullback reclaim in an uptrend

> **Summary.** A long-only, 4-hour BTCUSDT strategy document for the Bytex
> engine (`strategy.json`, schema version 2.0). It buys pullbacks inside an
> established uptrend instead of chasing breakouts: close above the 100-bar
> EMA (trend up) **and** RSI(14) below 52 (pullback has cooled momentum)
> **and** close crossing back above the 8-bar EMA (buyers reclaim the
> short-term trend). Risk is fixed before entry — stop 0.5 ATR under the
> prior 18-bar low, 0.5% of balance at risk, 25% notional cap, 1.8R target,
> breakeven after 1R, 42-bar time stop, one position at a time.
>
> **Headline result** (engine, parameters frozen before the window was
> extended): 2024-01-01 → 2026-12-31, 6,572 bars, **44 trades, 16 winners
> (36.4%), net +1,610.38 USDT (+1.61%)** on 100,000 USDT, max drawdown
> 4,457.79 (4.27%), commissions 1,970.32. The most recent 1,000 bars alone
> lost 306.61 USDT (−0.31%, 7 trades); both windows are reported in full
> below — neither is cherry-picked.
>
> **Limitations, up front.** 44 trades over three years is still a small
> sample and proves the rules execute and the risk controls behave, not
> that the strategy has an edge. It is long-only spot, so it sits idle
> through downtrends by design and says little about bear-market shorting.
> Commissions (0.10% per side on up to 25% notional) consume most of the
> gross edge; expectancy is only +0.03R per trade on the long window.
> Backtest fills are the engine's bar-path model, not live execution.

## Deliverables in this directory

| File | What it is |
| --- | --- |
| `strategy.json` | The strategy document (v2 graph: data → indicators → conditions → order → risk exit) |
| `backtest.json` | Runnable backtest config (SIM venue, 100,000 USDT, no parameter overrides) |
| `result.json` | Engine result for the **long window** (6,572 bars) — the submitted result |
| `result-long-window.json` | Same file as `result.json`, named explicitly |
| `result-short-window.json` | Engine result for the original 1,000-bar window |
| `instrument.json` | SIM BTCUSDT instrument definition used for the runs (fee 0.10%) |
| `independent-simulation.json` | Pre-engine standalone simulation of the short window (not engine output) |
| `README.md` | This file |

## Idea

Most trend-following entries pay up after momentum is already extended. This
strategy waits for the opposite moment inside a trend that is still intact:

1. **Trend filter** — the close is above the 100-bar EMA, so the longer trend
   is up. In a downtrend the strategy does nothing at all.
2. **Cooled momentum** — RSI(14) is below 52 at the signal bar, so a pullback
   has actually happened and momentum is not extended.
3. **Reclaim trigger** — the close crosses back above the 8-bar EMA on a bar
   close, i.e. buyers have taken the short-term trend back. This is the entry
   trigger; conditions 1 and 2 only arm it.

The difference from a plain EMA-crossover system is the arming logic: the
fast-EMA cross only counts when the slow trend is already up *and* momentum
has cooled, so the strategy buys the resumption of a trend after a dip
rather than every upward cross, including crosses inside downtrends and
crosses at already-extended momentum. The market assumption is narrow:
in an uptrend, a shallow pullback that quickly reclaims the short-term
average tends to continue more often than it reverses — and when it does
not, the structural stop under the pullback low bounds the loss to a
predefined fraction of balance.

## State machine

```
                 trendOk (close > EMA100)
                 AND rsiOk (RSI14 < 52)
                 AND reclaim (close crosses above EMA8, barClose)
  ┌──────────┐ ───────────────────────────────────▶ ┌──────────────┐
  │  Entry   │        market buy, onlyWhenFlat       │ In position  │
  │  (flat)  │                                       │              │
  └──────────┘ ◀───────────────────────────────────  └──────────────┘
        ▲            protect:closed                        │
        │         (stop / target / time stop)              │
        └──────────────────────────────────────────────────┘
   In position, risk.exit manages the trade alone:
   stop-market under range low − 0.5 ATR · limit target at 1.8R ·
   stop → breakeven after +1R · market close after 42 bars.
   Entry conditions are NOT re-evaluated while in position.
```

## Execution timing (as defined in `strategy.json` and the engine)

- **Signal and fill.** The reclaim condition uses `confirm: barClose`, so
  the signal is evaluated on the completed signal bar; the market buy fills
  at that bar's close (plus the engine's slippage model — e.g. the
  2026-08-11 08:00 UTC bar closed at 64,389.57 and filled at 64,394.78).
  There is no next-bar delay and no intrabar look-ahead: indicators use
  completed bars, and the stop's range low excludes the current bar
  (`excludeCurrent: true`).
- **Stop vs target inside one bar.** Both exits are resting orders
  (stop-market and limit). The engine walks each bar as an OHLC anchor
  path (open → nearer extreme → farther extreme → close, the default
  `OhlcPath` mode), so whichever level the path touches first fills first
  and cancels the other. It is not a fixed "stop always first" rule; the
  ordering assumption is the engine's documented one and is part of what
  the result depends on.
- **Time stop counting.** The 42-bar clock starts at the bar index where
  the position opened; when `current bar index − opened bar index ≥ 42`
  the position is market-closed. On 4-hour bars that is 7 days after the
  entry bar.
- **Trend filter scope.** The EMA100/RSI conditions gate **entry only**.
  Once in position, the `manage` phase contains no entry nodes; exits are
  governed solely by stop, target, breakeven trail and time stop. A trend
  flip mid-trade does not force an exit.
- **Breakeven trail.** Evaluated on bar closes: once the close is ≥1R in
  favour, the stop order is moved to the entry price. It never moves back.

## Parameters and why these values

All values are round, conventional numbers chosen for the logic, fixed
before either backtest window was run, and unchanged between the short and
long windows (see "Window extension" below).

| Parameter | Value | Reason |
| --- | --- | --- |
| Trend EMA | 100 bars (≈16.7 days) | Slow enough to define the regime on 4h bars and filter out downtrends, fast enough to re-arm within a swing. 50 reacts to noise; 200 (≈33 days) leaves the strategy idle through most recoveries. |
| Reclaim EMA | 8 bars (≈1.3 days) | A short average price must close back above to show buyers returned; much longer and the "reclaim" is just trend continuation at a worse price. |
| RSI cap | 52 | Just above neutral 50: momentum must have cooled from the pullback but need not be oversold. An earlier draft at 45 produced **zero** trades on the short window — by the time price reclaims EMA8, RSI has usually recovered past 45 — so 52 keeps the "cooled, not extended" meaning without making the setup impossible. |
| Stop range lookback | 18 bars (3 days) | The pullback's own structure: the lowest low of the prior 3 days. Long enough to contain the dip being bought, short enough to stay relevant to this entry. |
| Buffer under range low | 0.5 × ATR(14) | Puts the stop beyond the obvious level where stops cluster and wicks hunt, scaled by current volatility instead of a fixed percentage. |
| Risk per trade | 0.5% of balance | With a ~36% win rate and 1.8R target, losing streaks of 5–8 are normal; 0.5% keeps an 8-loss streak near −4% before the breakeven trail softens some losses. |
| Notional cap | 25% of balance | Binds when the stop is very tight, preventing the risk formula from levering a tiny stop distance into an outsized position (and outsized commissions). |
| Target | 1.8R | Needs a win rate above ~36% before costs to break even (1/(1+1.8)); set slightly under 2R because pullback continuations often stall before a full 2R. |
| Breakeven after | 1R | Once the trade has paid for its own risk, the worst case becomes roughly the round-trip commission instead of −1R; the cost is some trades stopped at breakeven that would have reached target. |
| Time stop | 42 bars (7 days) | A reclaim that has not worked within a week is treated as wrong; also caps exposure drift in sideways markets. |

## How to run

Engine commit used for the submitted results:
`861579d4de8e525087ecb58f7569b8584a2b1ac3` (.NET SDK 10.0.100).
`documents validate` passes with 0 warnings, including catalog checks.

Data: public Binance spot BTCUSDT 4-hour klines from
`data-api.binance.vision` (`/api/v3/klines?symbol=BTCUSDT&interval=4h`),
exported to CSV with columns `timestamp,open,high,low,close,volume`
(unix_ms timestamps, bar-open times). Two windows:

- **Long window (submitted `result.json`)**: 6,572 bars,
  2024-01-01 00:00 UTC → 2026-12-31 04:00 UTC (last bar closes 08:00 UTC),
  continuous with no gaps. CSV SHA-256:
  `4196c69c1d7501555b3633b531f544b2319b67069e4d37c0232d362948a6a36e`.
- **Short window (`result-short-window.json`)**: the most recent 1,000 bars,
  2026-07-17 20:00 UTC → 2026-12-31 04:00 UTC. CSV SHA-256:
  `fd06f14424663f466ca9ff1a61a19b99cfb5ce1231be511dea7219aef34c1f72`.

The bars are imported under the SIM venue so the run needs no venue account
or API key; `instrument.json` in this directory is the SIM BTCUSDT
instrument definition used (price precision 2, size precision 6,
maker/taker fee 0.10%).

From the repository root, with this directory at
`examples/community/HRHJ0417-pullback-reclaim/` and the chosen window's CSV
saved as `btcusdt-4h.csv` in the repository root:

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file examples/community/HRHJ0417-pullback-reclaim/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file ./btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/HRHJ0417-pullback-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/HRHJ0417-pullback-reclaim/backtest.json \
  --output ./reports
```

`backtest.json` uses the catalog at `./catalog`, starting balance
100,000 USDT, no parameter overrides; which window you reproduce depends
only on which CSV you imported. The engine writes
`reports/hrhj0417-pullback-reclaim/result.json`. Both windows were rerun
and reproduce the figures below exactly (apart from run timestamps and
elapsed time).

### Window extension, and why `result.json` is the long window

The strategy and every parameter were fixed and first backtested on the
1,000-bar short window (7 trades). Only afterwards was the window extended
to three years **with parameters completely frozen** — nothing was retuned
after seeing the long-window outcome, and both windows are reported here
regardless of sign, so there is no parameter peeking or window shopping.
The rules require an engine-generated `result.json`; the long window is
submitted as that file because 44 trades across bull, bear and sideways
regimes is materially stronger evidence than 7 trades in one mostly
falling market, while `backtest.json` reproduces either window from its
CSV as shown above.

## Engine backtest results

All figures in USDT, starting balance 100,000. R is measured against each
trade's initial risk (entry-to-stop distance × quantity, recovered from
the 1.8R target level in the result orders); expectancy in R is the mean
of per-trade R including commissions.

| Metric | Long window 2024-01-01 → 2026-12-31 (6,572 bars) | Short window 2026-07-17 → 2026-12-31 (1,000 bars) |
| --- | ---: | ---: |
| Positions | 44 (all closed, all long) | 7 (all closed, all long) |
| Winners / losers | 16 / 28 (win rate 36.4%) | 2 / 5 (win rate 28.6%) |
| Exits | 14 target, 27 stop, 3 time stop | 2 target, 5 stop |
| Ending balance | 101,610.38 | 99,693.39 |
| Net PnL | **+1,610.38 (+1.61%)** | **−306.61 (−0.31%)** |
| Total commissions | 1,970.32 | 346.41 |
| Max drawdown | 4,457.79 (4.27%) | 2,027.40 (2.03%) |
| Expectancy | +36.60 USDT/trade, **+0.03R/trade** | −43.80 USDT/trade, **−0.15R/trade** |
| Profit factor | 1.11 | 0.88 |
| Average winner / loser | +985.82 / −505.81 | +1,175.70 / −531.60 |
| Average duration | ≈2.8 days | ≈2.3 days |
| Time in market (exposure) | 11.3% of bars | 9.7% of bars |
| Sharpe / Sortino | 0.17 / 0.27 | −0.17 / −0.26 |

Sharpe is reported because the engine emits it, but it deserves little
weight here: with 44 (let alone 7) trades and ~11% exposure, the ratio is
dominated by idle-bar assumptions. Expectancy in R and the drawdown are
the more honest summaries: a small positive expectancy over three years,
a small loss over the most recent five and a half months, and commissions
of the same order as the entire net PnL — the edge, if any, is thin and
cost-sensitive. The last 7 trades of the long window are the same entries
as the short window; their PnL differs slightly because the balance (and
therefore position sizes) had compounded differently by then.

### Per-trade table — long window (`result.json`)

| # | Entry (UTC) | Entry px | Exit px | Exit | PnL (USDT) | R | Held |
| --- | --- | ---: | ---: | --- | ---: | ---: | ---: |
| 1 | 2024-02-06 00:00 | 42,905.56 | 44,545.38 | target | +905.68 | +1.70 | 2.0d |
| 2 | 2024-02-24 04:00 | 51,086.28 | 52,640.06 | target | +716.28 | +1.68 | 2.3d |
| 3 | 2024-03-15 20:00 | 69,624.92 | 64,622.66 | stop | -669.23 | -1.03 | 1.3d |
| 4 | 2024-03-17 12:00 | 68,038.48 | 63,617.46 | stop | -669.49 | -1.03 | 1.7d |
| 5 | 2024-05-24 12:00 | 68,373.23 | 67,207.79 | market | -323.86 | -0.50 | 7.0d |
| 6 | 2024-06-01 16:00 | 67,826.88 | 70,537.28 | target | +948.65 | +1.71 | 3.0d |
| 7 | 2024-06-09 12:00 | 69,642.82 | 68,146.12 | stop | -593.21 | -1.09 | 1.5d |
| 8 | 2024-07-24 08:00 | 66,484.00 | 64,997.92 | stop | -611.23 | -1.09 | 0.7d |
| 9 | 2024-07-25 20:00 | 65,987.72 | 65,987.72 | stop | -28.08 | -0.04 | 4.2d |
| 10 | 2024-09-17 04:00 | 58,737.24 | 61,645.99 | target | +1,156.03 | +1.73 | 1.7d |
| 11 | 2024-10-24 00:00 | 67,412.64 | 71,978.86 | target | +1,142.67 | +1.75 | 5.5d |
| 12 | 2024-11-02 04:00 | 69,818.92 | 68,336.10 | stop | -591.92 | -1.09 | 0.8d |
| 13 | 2024-11-03 20:00 | 69,067.00 | 67,048.23 | stop | -794.12 | -1.07 | 1.0d |
| 14 | 2024-11-05 04:00 | 68,935.00 | 73,545.72 | target | +1,091.43 | +1.74 | 0.8d |
| 15 | 2024-11-27 04:00 | 93,622.58 | 93,622.58 | stop | -33.92 | -0.05 | 6.3d |
| 16 | 2024-12-03 20:00 | 95,994.85 | 101,527.19 | target | +1,193.61 | +1.74 | 1.2d |
| 17 | 2024-12-11 00:00 | 97,512.10 | 105,234.06 | target | +1,190.24 | +1.75 | 4.8d |
| 18 | 2025-01-21 08:00 | 103,865.64 | 98,187.11 | stop | -726.85 | -1.04 | 5.8d |
| 19 | 2025-01-27 20:00 | 102,243.92 | 96,850.76 | stop | -670.95 | -1.04 | 5.8d |
| 20 | 2025-05-05 20:00 | 94,966.34 | 98,391.60 | target | +875.33 | +1.70 | 2.2d |
| 21 | 2025-05-15 12:00 | 103,271.67 | 103,271.67 | stop | -42.20 | -0.07 | 3.7d |
| 22 | 2025-05-29 08:00 | 108,835.88 | 106,167.14 | stop | -685.71 | -1.08 | 0.3d |
| 23 | 2025-07-02 04:00 | 107,133.39 | 108,519.46 | market | +280.85 | +0.48 | 7.0d |
| 24 | 2025-07-15 20:00 | 117,865.48 | 119,578.81 | market | +322.92 | +0.51 | 7.0d |
| 25 | 2025-07-24 08:00 | 118,707.24 | 115,490.59 | stop | -721.60 | -1.07 | 0.7d |
| 26 | 2025-07-25 20:00 | 117,622.16 | 114,014.56 | stop | -681.63 | -1.06 | 6.7d |
| 27 | 2025-09-20 12:00 | 116,054.25 | 114,346.08 | stop | -426.12 | -1.13 | 1.5d |
| 28 | 2025-10-09 08:00 | 122,785.30 | 119,893.88 | stop | -648.29 | -1.08 | 0.3d |
| 29 | 2025-10-10 08:00 | 121,665.81 | 118,969.20 | stop | -609.57 | -1.09 | 0.2d |
| 30 | 2026-01-08 20:00 | 91,296.50 | 95,867.92 | target | +1,206.70 | +1.73 | 5.0d |
| 31 | 2026-03-20 00:00 | 70,769.68 | 68,223.94 | stop | -703.58 | -1.05 | 2.3d |
| 32 | 2026-04-20 08:00 | 75,298.67 | 78,988.38 | target | +1,184.84 | +1.72 | 2.2d |
| 33 | 2026-04-29 00:00 | 77,061.20 | 75,289.35 | stop | -637.18 | -1.09 | 0.7d |
| 34 | 2026-04-30 12:00 | 76,571.37 | 80,248.27 | target | +1,161.23 | +1.72 | 3.5d |
| 35 | 2026-05-08 08:00 | 80,286.08 | 80,286.08 | stop | -51.29 | -0.10 | 4.2d |
| 36 | 2026-07-24 00:00 | 65,460.52 | 64,357.24 | stop | -482.53 | -1.12 | 0.5d |
| 37 | 2026-07-25 16:00 | 64,431.83 | 64,431.83 | stop | -51.02 | -0.14 | 1.8d |
| 38 | 2026-08-11 08:00 | 64,394.78 | 63,604.77 | stop | -363.28 | -1.16 | 0.2d |
| 39 | 2026-08-29 16:00 | 78,256.00 | 76,443.06 | stop | -639.00 | -1.09 | 3.0d |
| 40 | 2026-09-03 00:00 | 77,804.00 | 81,338.61 | target | +1,095.94 | +1.72 | 0.5d |
| 41 | 2026-09-09 04:00 | 79,338.72 | 77,271.94 | stop | -684.26 | -1.08 | 1.3d |
| 42 | 2026-09-11 12:00 | 78,811.12 | 75,982.31 | stop | -972.36 | -1.05 | 4.0d |
| 43 | 2026-09-26 08:00 | 84,256.48 | 84,256.48 | stop | -50.23 | -0.09 | 6.3d |
| 44 | 2026-12-30 04:00 | 48,751.80 | 51,373.84 | target | +1,300.68 | +1.73 | 0.8d |

### Per-trade table — short window (`result-short-window.json`)

| # | Entry (UTC) | Entry px | Exit px | Exit | PnL (USDT) | R | Held |
| --- | --- | ---: | ---: | --- | ---: | ---: | ---: |
| 1 | 2026-08-11 08:00 | 64,394.78 | 63,604.77 | stop | -356.43 | -1.16 | 0.2d |
| 2 | 2026-08-29 16:00 | 78,256.00 | 76,443.06 | stop | -626.94 | -1.09 | 3.0d |
| 3 | 2026-09-03 00:00 | 77,804.00 | 81,338.61 | target | +1,075.27 | +1.72 | 0.5d |
| 4 | 2026-09-09 04:00 | 79,338.72 | 77,271.94 | stop | -671.35 | -1.08 | 1.3d |
| 5 | 2026-09-11 12:00 | 78,811.12 | 75,982.31 | stop | -954.02 | -1.05 | 4.0d |
| 6 | 2026-09-26 08:00 | 84,256.48 | 84,256.48 | stop | -49.28 | -0.09 | 6.3d |
| 7 | 2026-12-30 04:00 | 48,751.80 | 51,373.84 | target | +1,276.14 | +1.73 | 0.8d |

## Independent check (not engine output)

Before writing the document, the same rules were simulated in a small
standalone script (Wilder RSI/ATR, EMA trend/reclaim, identical stop, target,
breakeven and time-stop rules) on the short window. Assumptions: 100,000 USDT
start, entry filled at the next bar's open, 0.10% fee and 0.02% slippage on
each side, and within a bar the stop is checked before the target
(pessimistic ordering). Full detail is in `independent-simulation.json`.

| Metric | Value |
| --- | --- |
| Trades | 7 |
| Wins | 2 (28.6%) |
| Net PnL | +144.78 USDT (+0.145%) |
| Max drawdown (mark-to-market) | 1,028.97 USDT (1.03% of start) |
| Sharpe (annualised, 4h MTM) | 0.15 |
| Exits | 2 target, 3 stop, 2 breakeven |

The independent check and the engine agree on the shape of the result — the
same 7 trades, the same 2 winners — but not on the sign of the PnL
(+144.78 here vs −306.61 in the engine). The difference is the fill model:
the script fills entries at the next bar's open with 0.02% slippage, while
the engine fills at the signal bar's close with its own stop/target
triggering, and the engine's commissions (346.41 total) are charged on the
full notional on every fill. The engine results are the authoritative
figures.

## Limitations

- 44 trades in three years (7 in the short window) is a small sample; the
  results show the rules execute and the risk controls behave as intended,
  not that the strategy has a proven edge. Expectancy of +0.03R/trade is
  within noise of zero.
- Long-only spot: no shorting, no funding, no leverage. The short window
  was mostly a downtrend (price fell from ~64k to ~49k with a rally in
  between), so the trend filter was idle for long stretches — by design,
  but it means that window says little about bull markets, and the long
  window's profit was earned mostly in 2024–2025 uptrends.
- Costs dominate: long-window commissions (1,970.32) exceed net PnL
  (1,610.38). A higher fee tier or worse slippage would erase the result.
- Intrabar ordering is the engine's OHLC-path assumption; a different
  ordering (e.g. stop-always-first) would change individual exits.
- Past performance of this or any backtest does not predict future
  results; this is a hackathon entry, not investment advice.

## AI assistance disclosure

This strategy, its document graph and this README were drafted with AI
assistance (Muse) at the author's direction. The author reviewed the rules,
ran the independent simulation and the engine backtests described above, and
is responsible for the submission. No existing example strategy was copied: the entry logic
(trend filter + cooled RSI + EMA reclaim), stop placement and risk rules are
original to this entry, using only the engine's documented node types.
